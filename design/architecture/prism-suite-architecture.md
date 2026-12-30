# Prism AI Suite: Strategic Product Architecture

| | |
|---|---|
| Status | Draft 0.5. Revised for five components: Prism AI Studio joins the suite as its experience (the owner's decisions S1 and S2 of 2026-12-24), and Prism-RAG becomes the context layer, as the [Prism-RAG change document](../design-changes/prism-rag-changes.md), draft 0.3, proposed. *Revised 2026-12-30:* nothing of the suite is released, and Prism-RAG's change into the context layer is the owner's decision, taken before release and made in the code. The statements of the current state in sections 1, 2, 3, 4 and 11 are brought to 2026-12-30, and section 12.2 records what the decision supersedes. Where the owner has not yet decided, section 12.2 says so |
| Date | 2026-12-25; revised 2026-12-30 |
| Covers | Prism AI Studio, Prism-Agents, Prism AI Workflow, Prism-RAG and Prism Gateway |
| Companions | [Simplification plan](../design-changes/prism-suite-simplification-plan.md), draft 0.4, written for four components; the change documents for [Prism AI Workflow](../design-changes/prism-ai-workflow-changes.md) and [Prism-RAG](../design-changes/prism-rag-changes.md) |

## 1. Summary

The Prism AI suite is five .NET components in four layers. Prism AI Studio is where people build and use AI solutions. Prism-Agents, Prism AI Workflow and Prism-RAG are the engines it composes. Prism Gateway is the one path from any of them to a language model.

| Layer | Component | Its job |
|---|---|---|
| Experience and composition | Prism AI Studio | Let people build, publish and operate AI solutions without writing code. |
| Agents | Prism-Agents | Decide what an agent may do, and record what it did. |
| Runs and context | Prism AI Workflow | Keep work alive across restarts, waits and approvals. |
| | Prism-RAG | Know what the organisation's content says, and where. |
| Model access | Prism Gateway | Reach any model under one set of rules, and account for every call. |

Dependencies point one way. Studio uses every component. Prism-Agents uses Prism AI Workflow for durable runs and Prism-RAG for knowledge. Prism AI Workflow and Prism-RAG sit side by side and do not need each other. Every component that calls a model reaches it through Prism Gateway, which depends on none of them. Nothing points up.

Each engine is useful alone, and Studio is the way to use them together without code. A solution built in Studio is complete with or without a context layer: Prism-RAG is the one optional component of a Studio deployment.

The suite is designed for the person who operates it. A deployment has one mandatory dependency (PostgreSQL), one identity and tenant model, one console, one durable run host, one approval queue, one model ledger, one audit trail and one telemetry pipeline. Section 7 states these as commitments and section 9 as requirements.

That is the target, and nothing of it is released. On 2026-12-30 all five components are built. Prism-RAG was first built as a platform, with a web client, a canvas, an agent runtime, a model gateway and a run host of its own; before anything was released, the owner decided that it is the context layer, and the code has been changed accordingly. Section 11 lists what was duplicated and what is left, and section 12.2 the decisions.

![Prism AI suite at a glance: Prism AI Studio on top of Prism-Agents, on top of Prism AI Workflow and Prism-RAG side by side, on top of Prism Gateway, connected by seams, with the suite contract crossing every seam and a shared foundation underneath](images/prism-suite-overview.svg)

*Figure 1. The suite at a glance. Who uses each layer (left), what each component owns (centre), the seams of section 4 (arrows), the suite contract of section 6 (right), and the foundation and operating model of section 7 (bottom).*

### 1.1 The suite as a whole

The Prism AI suite gives a .NET organisation AI that it runs on its own infrastructure and can hold to account: solutions that people build without code, answers that cite their sources, agents whose every action is bounded and recorded, model use that is metered and capped, and work that survives restarts and waits for people. It needs PostgreSQL and a model endpoint, hosted or local, and nothing else.

Before an organisation lets AI act on its behalf, it asks four questions: what did the system know, what was it allowed to do, who approved it, and can that be shown afterwards? Each component answers part of this, and the suite answers all of it. Prism-RAG says what the content says and where. Prism-Agents decides what an agent may do and records what it did. Prism AI Workflow keeps the work alive and asks a person when policy says so. Prism Gateway decides which model a call may use and records what it cost. Prism AI Studio holds what was built, who may use it and which version is live. Afterwards, an answer leads back to its citations, an action to its approval, a run to its model calls and their cost, and all of them to the published version that ran (section 8.5).

Five components become a suite because they share what an operator and an auditor care about: one workspace as the tenant of every component, one run identifier and one trace across them, one approval queue, one model ledger, one audit trail and one database. The person who runs it sees one system, through one console, with one of each thing (section 7).

### 1.2 Each component on its own

Each engine is complete without the others (principle 7). A feature that needs an absent component is switched off with a clear message, and nothing else fails (SUITE-OPS-8).

| Used alone | What it offers | What the user brings | How it runs |
|---|---|---|---|
| Prism AI Workflow | Durable business processes, with or without AI: runs that survive restarts, approval gates with quorum, deadlines and segregation of duties, approvals raised from inside a step, triggers on events between services, an event history for each run, and an operator console. Workflows are written in C# or as a JSON document. A model node reaches its model through Prism Gateway | Identity: the tenant comes from the authenticated caller | A library in the user's own service, or the reference host, on PostgreSQL or SQL Server stores |
| Prism-Agents | Governed agents in a .NET application: limits, budgets and loop control, tools and MCP connections under policy, a code sandbox, guardrails, approvals of tool calls, tenant policy and quotas, an audit record, and a kit to test and evaluate agents. Model access comes from Prism Gateway, which it carries | Knowledge, the end-user interface and authentication | An embedded library, or behind its optional server package with an operator console, or its reference host |
| Prism-RAG | A knowledge backend: connectors and ingestion, document intelligence, templates that name skills and supporting functions, compiled knowledge, retrieval as hybrid, graph, corrective or agentic strategies, cited answers, and memory, behind a REST API, an MCP server and a .NET client | Documents and data sources, and the application that asks | An API and workers, with Prism Gateway in process; no screen of its own |
| Prism Gateway | Model access for any .NET code: providers and connections, a tenant's own credentials, a catalogue with capability checks, routes and defaults, retry, fallback and rate limits, usage and cost for every call, quotas and a ledger. An optional host serves models over HTTP in OpenAI's form, with an operator console | Provider credentials | An embedded library, with in-memory stores, none, or PostgreSQL; or its own host |
| Prism AI Studio | Not used alone: it is the composition of the others. A visual canvas for agents, teams of agents, flows and context layers; a catalogue; publication as immutable versions; apps for end users (chat, API, webhooks, schedules, channels); accounts, workspaces and roles; one console | Nothing but the solutions to build | One host with roles, in which Prism-Agents, Prism AI Workflow and Prism Gateway run, and Prism-RAG too when a deployment has a context layer |

Prism AI Studio is never alone, and that is its value: installing it installs every layer, so an organisation that wants AI solutions without code gets the whole suite in one install and never has to assemble it.

### 1.3 Two engines together

| Together | What the pair adds | Seam |
|---|---|---|
| Prism-Agents and Prism AI Workflow | Durable, governed agents inside the user's own application. Each agent run is a Prism AI Workflow instance: it survives a restart at any step, a tool call that policy holds waits in the same approval queue as the steps of business workflows, and a step of a business workflow can itself be a governed agent. PostgreSQL is still the only service needed besides a model provider | S1 and S6, tight |
| Prism-Agents and Prism-RAG | Agents that know what the organisation's content says: retrieval with citations, the search and navigation toolset, and memory, as the user who asked. In one process, Prism-Agents also supplies the agent behind Prism-RAG's agentic retrieval strategy | S2, loose by default; S15, in process |
| Prism AI Workflow and Prism-RAG | Business processes that ask for cited evidence, or a cited answer, before a step decides or a person approves | S5, loose |

Prism Gateway is not a pair of its own, because every component that calls a model already uses it: Prism-Agents always (S8), Prism AI Workflow when a workflow has a model node (S9), Prism-RAG always (S10), and Studio for its catalogue, settings and playground (S11). What two components add is that, in one process, they share one registration of the gateway: one set of connections, one price table, one ledger and one quota for each tenant.

### 1.4 All together

With all five, Prism AI Studio is the front door. A builder draws an agent, a team or a flow on its canvas, and a context layer if the solution needs one, and publishes it. Publication turns the drawing into immutable artefacts, each in the form its component reads: agent plans for Prism-Agents, flow plans for Prism AI Workflow, templates for Prism-RAG. From then on the components find them themselves, by workspace, name and version; Studio is not on the path of a run.

Section 5 follows one request. An employee asks a chat app that Studio serves. Prism-Agents runs the published agent, retrieves passages from Prism-RAG as that employee, and calls the model through Prism Gateway. The model asks for a tool call that policy says a person must approve. The run parks without holding a process, the approver decides in Studio's inbox, which is Prism AI Workflow's queue, and the run resumes from its checkpoint and answers with citations. One workspace, one run identifier and one trace connect all of it.

An agent behaves the same wherever it runs: in a Studio app, as a step of a business workflow, or in a developer's own application. The operator runs one container with PostgreSQL in the Minimal profile, and scales out to separate roles without changing components. There is one backup, one audit trail with one export, one dashboard pack and one tested release of all five.

### 1.5 Start with one, grow into the rest

The seams are named and the contract is shared, so a second component is designed to join the first without a migration: it uses the same tenant identifier, the same database with a schema of its own, the same telemetry names, and the same registration of Prism Gateway.

| Starting point | First step | Next steps |
|---|---|---|
| AI solutions for an organisation, built without code | Prism AI Studio | Prism-RAG, when a solution needs a context layer. The rest comes with Studio |
| A knowledge backend for an application of one's own | Prism-RAG | Prism-Agents when the application's agents should use it; Studio when people should build on it without code |
| An AI feature in a .NET application | Prism-Agents, in process | Prism AI Workflow when runs must survive restarts or wait for approval; Prism-RAG when agents need the organisation's knowledge |
| A business process that must not lose its place | Prism AI Workflow | Prism-Agents when a step should be done by an agent; Prism-RAG when a step needs cited evidence |
| Several model providers under one budget | Prism Gateway | Prism-Agents when calls become agents; Prism AI Workflow when they become steps of a process |

This is the target, and on 2026-12-30 nothing of it is released: not the suite, and not any of its five components. The sources carry version 1.0.0 and the repository has a tag `v1.0.0`; both name the version being prepared, and neither is a release. Every component is built on .NET 11. Prism AI Studio is built: all 96 work packages of its plan are done. Prism-Agents is built and in review. Prism AI Workflow has made the suite's changes for its release 1.0.0. Prism-RAG has been changed into the context layer, by the owner's decision taken before release: all 58 work packages of that plan are done, and the platform it was first built as is kept under the tag `prism-rag-platform-fixed-point`, never released. Prism Gateway is built, and its source carries 1.0.0 in place of 1.0.0-alpha.1 (section 2.1).

## 2. The five components

### 2.1 At a glance

| | Prism AI Studio | Prism-Agents | Prism AI Workflow | Prism-RAG | Prism Gateway |
|---|---|---|---|---|---|
| The question it answers | What did we build, who may use it, and is it working? | What may this agent do, with which tools and budget, for which tenant, and what did it do? | Did this process run, who approved each step, and what happens if a server dies halfway? | What does our content say, and where exactly does it say it? | Which model may this call use, for whom, at what cost, and what happens when the provider fails? |
| Typical user | Builders of solutions, end users of apps, administrators, operators | Developers who put agents into a .NET application | Developers of business processes, operators, approvers | Developers of applications that need knowledge; Studio | Developers of the other components and of any .NET application; operators of models |
| Ships as | A host with a web client, as the NuGet packages `PrismAI.Studio.*` | Libraries, an optional server with an operator console, a reference host and a command-line tool, as `PrismAI.Agents.*` | A library, a reference host and an operator console, as `PrismAI.Workflow.*` | An API, workers, a command-line tool and a .NET client, as `PrismAI.RAG.*` | Libraries, an optional host with an operator console, and the `prism-gateway` tool, as `PrismAI.Gateway.*` |
| Useful alone when | It is not used alone | An application needs governed agents, and has its own knowledge and its own UI | A process needs durability, approval gates or event triggers, with or without AI | An application needs cited retrieval over its organisation's content | Code needs several providers under one policy, with usage, cost and quotas |
| Licence | Apache-2.0 | Apache-2.0 | Apache-2.0 from release 1.0.0; Prism Flowline's releases stay MIT | Apache-2.0 | Apache-2.0 |
| State on 2026-12-30 | Built: 96 work packages, all done; not released | Built: of 98 work packages, 65 done and 33 in review; not released | Release 1.0.0 built with the suite's changes FL-1 to FL-13, on .NET 11 and MAF 1.29.0; not released. Latest published: Prism Flowline 1.1.1 | Changed into the context layer before any release, on .NET 11: 58 work packages, all done; not released. The platform it was first built as (131 work packages, on .NET 10 and MAF 1.28) is kept under the tag `prism-rag-platform-fixed-point`, never released | Built, with 1.0.0 in its source: of 62 work packages, 45 done, 13 in review, 2 in progress and 2 not started; not released |

### 2.2 Prism AI Studio: the experience and composition layer

**Purpose.** Be the place where a person builds a complete AI solution without writing code, publishes it onto the other components, serves it as an app, and operates it.

**Owns**

- Accounts, sign-in, workspaces, members, roles, grants and keys. A workspace is the tenant of every component.
- Solutions, their designs and drafts, versions and releases, and the gallery of templates.
- The canvas language: the design document, the node catalogue, references, expressions and validation.
- Compilation and publication: from a design to immutable artefacts, in one transaction.
- The runtime pack: the sources through which Prism-Agents and Prism AI Workflow read published agents and flows, and the node pack that flows are made of.
- Apps: chat, API, webhooks, schedules, messaging channels, sessions and their transcripts.
- The catalogue of what can be drawn, served by the installed components.
- One console for operators: runs, the approval inbox, usage, audit, health, evaluation.

**Does not own**

- Any engine. An agent runs in Prism-Agents, a flow in Prism AI Workflow, a model call passes Prism Gateway, and knowledge comes from Prism-RAG. Studio adds no agent loop, no durable host, no model client, no retrieval and no sandbox.
- The records the components keep: model connections and usage, agent runs and the audit trail, workflow instances and approvals, datasets and memories. It edits and reads them through the components' interfaces.

### 2.3 Prism-Agents: the agent layer

**Purpose.** Let a developer define an agent and trust what it does: bound in cost and steps, limited to the tools and data its tenant allows, and fully recorded.

**Owns**

- The agent definition and the controls on its loop: limits, budgets over a tree of runs, loop detection.
- What belongs to a run around each model call: the step journal that makes a step repeatable, the agent's models and fallback models, its deadline and its budget.
- Tools: registration, MCP connections, risk classes, policy, the outbound network guard.
- The code sandbox: providers, the executor and the image.
- Guardrails on input, output and tool calls.
- Tenant policy and quotas for agents.
- The audit store of the deployment, and the record of what an agent did.
- The testing and evaluation toolkit for agents.
- The agent behind Prism-RAG's agentic retrieval, in a host that has both.

**Does not own**

- Model access. It asks Prism Gateway for a client at every step.
- Durable execution and approval mechanics. It defines a run-host port and uses Prism AI Workflow behind it.
- Retrieval, ingestion or memory. It consumes Prism-RAG.
- Authentication, and the definitions a builder draws. Its host authenticates; in the suite, Studio supplies the definitions through Prism-Agents' own source interface.

### 2.4 Prism AI Workflow: the run layer

**Purpose.** Run a workflow as a durable, observable instance that survives a restart and can wait for a person or an event for as long as it takes.

**Owns**

- The life of a run: the lease, the checkpoints, resumption on any instance, retries, cancellation, yield at a superstep boundary, and graceful drain.
- Approvals: who may approve, how many must agree, by when, what happens on expiry, escalation, segregation of duties, tenant policy with floors that a tenant cannot lower, approvals raised from inside a node, and the approval queue.
- The event history of each run, and its live stream.
- Triggers and waits on business events between services.
- Authoring of business workflows, in C# or as a JSON document. In the suite, Studio's flow plans reach it through its own source interface.

**Does not own**

- What an agent may do inside a step. That is Prism-Agents, whose agent node a workflow can use.
- Model access. Its model node asks Prism Gateway for a client.
- Knowledge. That is Prism-RAG.
- Identity, and an interface for end users.

### 2.5 Prism-RAG: the context layer

**Purpose.** Turn an organisation's content into governed, searchable knowledge, and serve it to whatever asks: as ranked passages, as a graph, as memory, or as an answer that cites its sources.

**Owns, in the target**

- Content: datasets, documents and their generations, chunks, metadata, access lists; connectors and their synchronisation.
- Understanding content: parsing and layout analysis, chunking, enrichment, extraction.
- Templates for ingestion, extraction, compilation and retrieval, the skills they name and the supporting functions they call.
- Compiled knowledge: trees, page indexes, graphs, communities, timelines, wikis.
- Retrieval: one pipeline, the strategies hybrid, graph, corrective, agentic and SQL, citations, a stateless answer operation, evaluation of retrieval.
- Memory: messages, extracted items, forgetting.
- Its interfaces: a REST API, an MCP server, a .NET client, a command-line tool.

**Does not own**

- Any screen, the canvas, assistants, apps or channels. They are Studio's.
- Users, sign-in and workspaces. They are Studio's, or the host's; Prism-RAG keeps keys and grants.
- An agent loop, tools, a sandbox, a run host or approvals. They are Prism-Agents' and Prism AI Workflow's; agentic retrieval and skill scripts reach them through host interfaces.
- Model access, usage and cost. That is Prism Gateway, which it carries.

Prism-RAG held all of these when it was first built, as a platform, before the other components existed. Before anything was released, the owner decided that they leave it. The [change document](../design-changes/prism-rag-changes.md) designed the move, the [Prism-RAG design set](../../products/Prism-RAG/design/README.md) specifies the result, and the move is made (its [implementation status](../../products/Prism-RAG/design/implementation/STATUS.md)).

### 2.6 Prism Gateway: the model access layer

**Purpose.** Be the one path from a Prism component to a language model: a caller asks for a model, a route or a default, and receives an ordinary `IChatClient`, `IEmbeddingGenerator` or reranker, with policy, resilience and accounting behind it.

**Owns**

- Providers: Anthropic, OpenAI and endpoints that speak its protocol, and Ollama, each in a package; a third party can add one.
- Connections and credentials: a deployment's connections, a tenant's own credentials, and connections that a host supplies.
- The catalogue: what each model is and can do, checked before a provider is called; routes and defaults.
- The call pipeline: retry at one level, fallback over a route, timeouts and a deadline, rate limits with an interactive and a background lane.
- Accounting: one usage record for each call, cost from a price table, one ledger for the deployment, quotas for each tenant.
- An optional HTTP form in OpenAI's shape, management routes, an operator console and a command-line tool.

**Does not own**

- The agent loop, tool calling, guardrails, approvals, retrieval, prompt templates or workflows.
- Identity. The tenant is an argument of every request, which the host takes from the authenticated caller.

It is built on `Microsoft.Extensions.AI` alone, and depends on no other component and not on MAF. That is what lets all four others share it.

## 3. One owner for every concern

A concern has one owner. The other components reach it through the owner's interface and do not build their own.

| Concern | Owner | How the others use it | Today, 2026-12-30 |
|---|---|---|---|
| The product experience: canvas, apps, channels, the web client | Prism AI Studio | — | Studio's: its web client is built new, and the canvas and the experience modules moved to it from Prism-RAG, which has no screen |
| Identity: accounts, workspaces, roles | Prism AI Studio when the suite runs as a platform; otherwise the host application | Every component takes the tenant and principal from the authenticated caller, in the claims of the suite contract | Studio's accounts and workspaces are built. Prism-RAG's Identity module is gone: it takes the tenant and the principal from the caller, and keeps keys and grants |
| Authoring formats | Studio's canvas document for people; Prism AI Workflow's JSON document and C# for developers; MAF's declarative format for interchange | Studio compiles its documents to artefacts the components read | Prism-RAG's canvas document has moved to Studio. No further format is to be added |
| Operator console | Prism AI Studio, for the suite | Each component keeps its own console for use alone | Studio's console is built. Prism AI Workflow, Prism-Agents and Prism Gateway keep theirs; Prism-RAG has none |
| Durable runs: leases, checkpoints, resumption | Prism AI Workflow | Prism-Agents through its run-host port; Studio's flows through its definition source | One host: Prism-RAG's built-in host is deleted, and its ingestion runs on its job queue |
| Approvals and the approval queue | Prism AI Workflow | Tool-call approvals of Prism-Agents; gates of Studio's flows; Studio's inbox shows the queue | One queue: Prism-RAG's approval requests left it with the canvas |
| Run event history and live stream | Prism AI Workflow | Projected to the events each component publishes, and to Studio's apps | Prism-RAG's run events left it with its run host |
| Agent loop controls and budgets | Prism-Agents | Studio's agents and teams; Prism AI Workflow's agent node; Prism-RAG's agentic strategy | One runtime: Prism-RAG's is gone from it |
| Tools, MCP client, tool policy, sandbox, guardrails | Prism-Agents | Studio's catalogue is the screen in front of them | Prism-RAG's are gone from it: its tool plugins left with the experience, and its sandbox is deleted |
| Model access: providers, connections, routes, retry, fallback | Prism Gateway | Every component that calls a model; Studio edits a workspace's settings | Every component uses it. Prism-RAG's own model gateway is deleted |
| Usage, cost and quotas for models | Prism Gateway | Each component reads usage from the response; Studio's usage screens read the ledger | Prism-RAG's model calls are metered by Prism Gateway, its only path to a model. Prism AI Workflow's price table is obsolete |
| Knowledge, retrieval, citations, memory | Prism-RAG | Prism-Agents over its API, MCP server or contracts in process; Prism AI Workflow over its API; Studio publishes templates and manages datasets through its client | One owner already |
| Outbound network guard | Prism-Agents; Prism AI Workflow and Prism-RAG keep one each for their own calls | Prism Gateway checks endpoints through the guard its host supplies | Three implementations, to be held to one set of vectors |
| Audit trail | Prism-Agents holds the store | Prism AI Workflow, Prism Gateway, Prism-RAG and Studio write into it through their audit interfaces | Several mechanisms; Prism-Agents' is chained per tenant. Prism-RAG's hash-chained log is deleted: it writes its events to a sink the host supplies |
| Evaluation | Prism-Agents for agent behaviour; Prism-RAG for retrieval quality | Studio runs evaluation sets as a gate before publication | No overlap |

## 4. Where the components meet

Fifteen seams have been numbered; thirteen are current. A seam is either tight (one process, one release) or loose (HTTP, independent versions). Loose is the default, and tight is chosen where one record of a run, or one ledger, is worth the coupling.

| # | From and to | What crosses | Contract | Coupling | State on 2026-12-30 |
|---|---|---|---|---|---|
| S1 | Prism-Agents to Prism AI Workflow | Durable runs, and approvals of tool calls | The run-host port, with Prism AI Workflow embedded (`PrismAI.Agents.PrismWorkflow`) | Tight | Built, in review |
| S2 | Prism-Agents to Prism-RAG | Retrieval as a strategy, cited answers, the search and navigation toolset, memory, skills | REST API with `PrismAI.RAG.Client`; MCP server; or the same contracts in process (`PrismAI.Agents.PrismRag`) | Loose by default | Built in Prism-Agents against Prism-RAG's API as it was on 2026-12-24, in review. Prism-RAG has since built the strategies and the answer operation; Prism-Agents' connection has not been changed for them |
| S3 | — | — | — | — | Withdrawn: Prism-RAG runs no agent of its own. S15 takes its place |
| S4 | — | — | — | — | Withdrawn: Prism-RAG runs no workflow and needs no workflow host |
| S5 | Prism AI Workflow to Prism-RAG | Cited evidence, or a cited answer, for a step | REST API with a key | Loose | Works for Prism-RAG's routes, the answer operation among them |
| S6 | Prism AI Workflow to Prism-Agents | A step of a workflow is a governed agent | `AgentNode`, which ships in a Prism-Agents package, so the dependency still points down | Tight | Built, in review |
| S7 | An agent to Prism AI Workflow | An agent hands a decision to a business process | A tool that starts or signals a workflow over Prism AI Workflow's HTTP API | Loose | Target. No work is planned yet |
| S8 | Prism-Agents to Prism Gateway | A model client for each step, tagged with the run, session, agent and step | `IModelGateway`, in process | Tight | Built, in review |
| S9 | Prism AI Workflow to Prism Gateway | A model client for each call of a model node | `IModelGateway`, in process | Tight | Built (FL-6), not released |
| S10 | Prism-RAG to Prism Gateway | Every chat, embedding and reranking model | `IModelGateway`, in process. No connection source: connections are the workspace's settings in the gateway | Tight | Built: the gateway is Prism-RAG's only path to a model; not released |
| S11 | Studio to Prism Gateway | A workspace's settings and quotas; the catalogue of models; usage sums; a client for the playground | Its administration, catalogue, usage and gateway interfaces; or its management routes | Tight, or loose | Built with Studio; not released |
| S12 | Studio to Prism-Agents | Agent definitions, on request; a tenant's settings; runs, events and pending inputs; the audit trail | `IAgentDefinitionSource`, implemented by Studio's runtime pack; the administration, runner and audit interfaces; or the server routes | Tight for definitions; loose possible for the rest | Built with Studio; not released |
| S13 | Studio to Prism AI Workflow | Workflow definitions, on request; node executors; instances, approvals and their decisions; erasure | `IWorkflowDefinitionSource`, implemented by Studio's runtime pack; the node interfaces; the instance and approval services; or the HTTP API | Tight for definitions and nodes; loose possible for the rest | Built with Studio; not released |
| S14 | Studio to Prism-RAG | Templates and skills, at publication; the catalogue of stages, functions and strategies; management of datasets and sources; retrieval tests | `PrismAI.RAG.Client` over the published API; or the contracts in process | Loose by default; optional | Built with Studio, over Prism-RAG's API; not released |
| S15 | Prism-Agents to Prism-RAG, as its host | The agent behind the agentic strategy, and a runner for skill scripts | Prism-RAG's host interfaces `IAgenticRetriever` and the script runner, implemented in `PrismAI.Agents.PrismRag` | In process | Prism-RAG's side is built: the host interfaces, and the agentic strategy, which is refused with a clear code while no host supplies a retriever. The implementation in `PrismAI.Agents.PrismRag` is not built |

Supplying a definition is tight by nature: the component calls an interface in its own process. That is why Studio's runtime pack is a package apart from its design part, installed wherever agents and workflows run.

Prism Gateway's optional host, which serves models over HTTP in OpenAI's form, is not a seam between components. It is for callers that are not .NET code, or for one point of egress.

Three things cross every seam and are not seams themselves: the tenant, the trace and the audit record. Section 6 fixes how each is carried.

## 5. A request, end to end

An employee asks a chat app that Studio serves. The agent behind it needs knowledge and one tool call that policy says a person must approve.

![Sequence of a request: the employee asks a Studio app, Prism-Agents runs the published agent on a Prism AI Workflow instance, retrieves from Prism-RAG as the employee, calls the model through Prism Gateway, the run parks for an approval decided in Studio's inbox, resumes, and the answer returns with citations](images/prism-suite-request.svg)

*Figure 2. A request, end to end. The numbers are the steps referred to below.*

One workspace, one run identifier and one trace run through every step. Studio is at the edge: it authenticates the employee, starts a run of the published version, shows the approval in its inbox and the answer in the app. It runs nothing itself. Prism-RAG retrieves as the employee, so their access to documents applies. Every model call passes Prism Gateway, which applies the workspace's routes and quotas, retries or falls back when a provider fails, and records the call's usage and cost against the workspace and the run. The run survives a restart at any step after the third. Without a context layer, steps 4 and 5 do not happen and nothing else changes.

## 6. The suite contract

The components stay consistent through a short written contract, not through a shared library. Each component implements it, and a conformance kit tests it. A shared code base would cost more to version than these conventions cost to keep.

| Topic | Convention |
|---|---|
| Tenant | One identifier. A Studio workspace is the tenant in every component. It is bound to the authenticated principal: it comes from a `tenant_id` claim, or the caller chooses it among the workspaces the principal belongs to. A tenant header that is not checked against the principal is accepted in development only. Over HTTP between components it is in a short-lived token signed for that call's audience |
| Run identifier | One identifier for a run in every component. It is the idempotency key of the Prism AI Workflow instance, a tag on each of the run's model calls in Prism Gateway's ledger, and recorded on Studio's session |
| Trace context | The W3C `traceparent` header travels on every HTTP and MCP call between components. It is stored with the instance when a run parks, and resumed work links back to it |
| Telemetry names | Service namespace `prism`. Service names `prism-studio`, `prism-agents`, `prism-workflow`, `prism-rag`, `prism-gateway`. Attributes `prism.tenant.id`, `prism.run.id`, `prism.session.id`. The OpenTelemetry generative AI conventions for model and tool spans. Metric names start with `prism.<component>.` |
| Audit record | One shape: tenant, actor, action, target, outcome, time in UTC, run id, trace id, and a hash that covers the previous record. Content is referred to by hash and not copied |
| Outbound guard | The same refusal rules and the same test vectors in every component: loopback, private, link-local and cloud metadata addresses are refused unless allow-listed, and every redirect is checked |
| Health | `/health/live` and `/health/ready` on every host. Readiness reflects required dependencies only |
| Configuration | .NET configuration with keys under `Prism:<Component>:`, such as `Prism:Studio:`, `Prism:Agents:`, `Prism:Workflow:`, `Prism:Rag:` and `Prism:Gateway:`. Settings are validated at start-up, and an error names the setting and the fix |
| Errors | Problem details with a stable code over HTTP, and a flag that says whether a retry can succeed. Model refusals use Prism Gateway's codes (`model.*`, `quota.*`, `gateway.*`) in every component |
| Database | One PostgreSQL database per deployment, one schema per component (`prism_studio`, `prism_agents`, `prism_workflow`, `prism_gateway`, and Prism-RAG's own), row-level security on every tenant-owned table, versioned SQL migrations in each component. The session settings that carry the tenant to row-level security are to be one pair for all components; today they differ (section 11) |
| Time and identifiers | UTC in RFC 3339. Identifiers are time-ordered and opaque |
| HTTP APIs | *Proposed 2026-12-26:* base paths and versions, actions, tenant addressing, paging, errors with a shared code registry, concurrency, idempotency, operations, streams, permission names, and OpenAPI descriptions served with a Scalar reference. See the [API surface report](../design-changes/prism-suite-api-surface.md), section 6 |

## 7. Operating model: one of each

Simplicity for the operator comes from having one of each thing. Each row is a commitment that the components hold between them.

| One | What it means | Delivered by |
|---|---|---|
| Mandatory dependency | PostgreSQL, and a model endpoint. A search store, object storage, a cache and a broker add capacity and are never needed for correctness | Every component |
| Identity and tenant | One sign-in and one tenant identifier across the suite | Prism AI Studio, or the host application |
| Console | One place to see runs, approvals, usage, audit and health across the components | Prism AI Studio |
| Durable run host | Every durable run, of an agent or a flow, is a Prism AI Workflow instance | Prism AI Workflow |
| Approval queue | A person approves agent tool calls and flow steps in one place | Prism AI Workflow, shown in Studio's inbox |
| Agent runtime | An agent behaves the same in a Studio app, in a workflow or in a developer's own application | Prism-Agents |
| Model ledger | Every model call of every component is metered in one ledger, priced from one table and held to one quota per tenant | Prism Gateway |
| Audit trail | One hash-chained trail per deployment, with one export | Prism-Agents |
| Telemetry pipeline | One OpenTelemetry export, one set of names, one dashboard pack | The suite contract |
| Configuration model | One mechanism, one key root, validation at start-up | The suite contract |
| Backup | One PostgreSQL backup, with the file store, restores everything | Every component |
| Upgrade | A suite release is a tested set of five component versions on one .NET version and one MAF version | The release train |

### 7.1 Deployment shapes

The suite ships no installer. In the suite, Prism AI Studio's host is the application, and its roles are chosen by configuration: `design`, `apps`, `runtime` (Prism-Agents and Prism AI Workflow with Studio's runtime pack, and Prism Gateway beside them), `context` (Prism-RAG's API and workers, when a deployment embeds it), `scheduler` and `channels`.

| | Minimal | Standard | Scale |
|---|---|---|---|
| For | Evaluation, small teams | Most production use | Many workspaces, heavy use |
| Processes | One container with every role | `design` and `apps` together, twice; `runtime` twice; `context` with its workers; sandbox executors | Each role on its own, on Kubernetes |
| Components | In process | In process within a role; `context` over HTTP | Prism Gateway's host as one point of egress; Prism-RAG as its own deployment |
| Database | PostgreSQL, one database, one schema for each component | The same, managed or highly available | The same, with a read replica |
| Optional parts | A context layer | Object storage, a cache, a specialised search store | The same, with a broker |
| Sandbox | Off, or a local container engine | Container provider with a user-space kernel | Remote executor pool |

![The Minimal profile: one container with Prism AI Studio, Prism-Agents, Prism AI Workflow and Prism Gateway, and Prism-RAG when the deployment has a context layer, connected to PostgreSQL with one schema per component, a model endpoint reached through Prism Gateway, and an optional OpenTelemetry collector](images/prism-suite-minimal-profile.svg)

*Figure 3. The Minimal profile.*

A team that uses one engine alone has a simpler shape still: Prism AI Workflow or Prism-Agents as a library inside its own service, or Prism-RAG's API and workers, each with Prism Gateway registered beside it when it calls models.

### 7.2 Everyday operations

| Task | The one way to do it |
|---|---|
| Install | Start the profile's assets. The first start applies migrations and creates the first administrator |
| Upgrade | Move to the next suite release. The migrations run before the new version starts, and a host refuses a schema it does not support. A rolling upgrade works within a minor version, and a published version keeps running, because its artefacts are rebuilt by their own version's builder |
| Back up and restore | Back up PostgreSQL and the file store at one point in time. After a restore, parked runs resume |
| Scale | Add instances. Any instance can resume any run, because leases live in the database, and quotas hold across instances, because their counters do too |
| Rotate a secret | Change it in the secret provider. It takes effect without a restart |
| Offboard a workspace | One operation removes the workspace's data from every component and leaves its audit records for their retention period |
| Find out why a run failed | Open the run by its identifier in Studio's console. Its timeline, trace, approvals, model calls, cost and the published version it ran hang off that one identifier |

## 8. Monitoring and traceability

### 8.1 Identifiers that tie everything together

| Identifier | Names | Links |
|---|---|---|
| Tenant id | A workspace | Everything below |
| Trace id | One user action | Spans in every component, and log lines |
| Release and version | One published version of a solution | The artefacts it holds, and every run that used them |
| Run id | One run | The Studio session, the Prism AI Workflow instance, the Prism-Agents run record, and the run's usage records in Prism Gateway |
| Session id | One conversation | The runs that share its history |
| Step and tool-call id | One model call, and one tool call it asked for | The model response and its usage record, the tool result, the sandbox execution |
| Approval id | One request for a decision | The tool call or the flow node, the approvers, the policy version |
| Source ids | Dataset, document, document generation and chunk | A citation in an answer |
| Audit record id | One audited fact | The actor, the run and the previous record |

### 8.2 Tracing

- One trace covers a user action from Studio's edge through retrieval, model calls, tool calls and workflow steps, in every component.
- A run that parks for an hour or a week is still one story. The trace context is stored with the instance, and the resumed work links to the trace that started it.
- Model and tool spans follow the OpenTelemetry generative AI conventions. Prism Gateway emits the model spans, and Prism-Agents the tool spans.
- Prompt and response content stays out of telemetry unless the operator turns it on.

### 8.3 Signals that say whether the suite is healthy

| Signal | Meaning | Owner |
|---|---|---|
| App latency | Time from a message to the first token and to the last | Prism AI Studio |
| Publication failures | Designs refused at validation or publication | Prism AI Studio |
| Retrieval latency and hit rate | How long retrieval takes, and how often it returns nothing | Prism-RAG |
| Ingestion lag | Age of the oldest document that is waiting to be indexed | Prism-RAG |
| Run success rate and duration | Share of runs that complete, and how long they take | Prism AI Workflow |
| Pending age | Age of the oldest run that is waiting for an instance to claim it | Prism AI Workflow |
| Approval wait | Time from a request to its decision, and the share that expire | Prism AI Workflow |
| Model tokens, cost, errors and fallbacks | By tenant, feature, provider and model | Prism Gateway |
| Quota and rate-limit refusals for models | Calls refused because a tenant's quota is spent or a lane is full | Prism Gateway |
| Tool and sandbox failures | By tool, and by sandbox provider | Prism-Agents |
| Agent budget and limit stops | Runs that were stopped or refused by an agent's limit or budget | Prism-Agents |

Dashboards and alert rules for these signals ship as files with the deployment assets: a suite overview, a view for one workspace, and a drill-down for one run. Studio's console shows the same signals.

### 8.4 A timeline that does not depend on the telemetry backend

Every run has a persisted, ordered event history in Prism AI Workflow. It is the user-visible timeline of the run and the source of lifecycle events. It works when no telemetry backend is installed, which the Minimal profile allows.

### 8.5 Audit and lineage

Traceability means that an auditor can start from any result and walk back to its causes.

![Lineage: an answer leads back to citations, chunks, a document version and the source item; an action to its tool call, approval, approvers and policy version; a run to its published version, agent version, model calls and their cost in Prism Gateway's ledger](images/prism-suite-lineage.svg)

*Figure 4. Audit and lineage. Box colours show which component holds each record.*

- **From an answer** to the passages that were supplied, the document generation each came from, and the source item.
- **From an action** to the tool call, the approval that allowed it, who approved, and the policy that required approval.
- **From a run** to the published version and agent it ran, every model call, and what each cost in Prism Gateway's ledger.
- **From a change of settings or a publication** to the person who made it.

One audit trail per deployment holds the facts, chained by hash so that a missing or changed record is detectable. Content is referred to by hash, so deleting a conversation leaves the trail intact.

## 9. Suite requirements

These requirements bind the suite as a whole. Each component keeps its own requirements, and nothing here lowers them. Targets marked as taken from Prism-RAG are its published ones. The other numbers are proposals.

### 9.1 Simplicity and operation

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-OPS-1 | The Minimal profile runs all five components in one application container with PostgreSQL and nothing else, and runs without Prism-RAG when the deployment has no context layer | Deployment test, with and without Prism-RAG |
| SUITE-OPS-2 | From the published assets, an operator reaches a cited answer from a Studio app whose agent used one approved tool call within 30 minutes | Timed walkthrough |
| SUITE-OPS-3 | No optional component is needed for correctness. A cache, a broker, object storage and a specialised search store only add capacity | Deployment test without them |
| SUITE-OPS-4 | The migrations of every component bring the database to the version a suite release needs, from one command. A host refuses to start against a schema that it does not support | Upgrade test |
| SUITE-OPS-5 | One backup of PostgreSQL and the file store restores the suite. Recovery point 15 minutes, recovery time 2 hours (taken from Prism-RAG) | Restore drill |
| SUITE-OPS-6 | Every setting is documented by generation and validated at start-up, under one key root | Asset validation |
| SUITE-OPS-7 | One operation removes a workspace's data from every component | Offboarding test |
| SUITE-OPS-8 | Each engine works alone. A suite feature that needs an absent component is switched off with a clear message, and nothing else fails | Tests of each component alone |

### 9.2 Monitoring and traceability

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-OBS-1 | One trace spans a user action across the components, including across a durable wait | Trace-shape test |
| SUITE-OBS-2 | Every span, log line, run event, usage record and audit record carries the tenant id, and the run id where there is one | Inspection test |
| SUITE-OBS-3 | Every run has a persisted timeline that needs no telemetry backend | Functional test |
| SUITE-OBS-4 | Dashboards and alert rules for the signals of section 8.3 ship with the deployment assets | Asset review |
| SUITE-OBS-5 | From an answer, its sources can be listed; from an action, its approval; from a run, its model calls, cost and published version. Each is one documented query | Lineage test |
| SUITE-OBS-6 | A deployment has one audit trail, chained by hash, with one export and one verification operation | Audit test |
| SUITE-OBS-7 | Content is absent from telemetry by default in every component | Log and trace inspection |

### 9.3 Reliability

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-REL-1 | In the Standard and Scale profiles, any one instance can be stopped without losing committed work | Chaos test |
| SUITE-REL-2 | Durable work runs at least once, with effects that are safe to repeat. The components describe this in the same words | Chaos test, document review |
| SUITE-REL-3 | Availability of 99.9% a month in the Scale profile, not counting provider outages (taken from Prism-RAG) | Operations objective |
| SUITE-REL-4 | A host stops accepting work and finishes or checkpoints what is in flight within 30 seconds (taken from Prism-RAG) | Shutdown test |
| SUITE-REL-5 | The loss of one dependency degrades only the features that need it. Without sandbox executors, code tools are unavailable. Without the context layer, an agent follows its configured policy. When a provider fails, Prism Gateway falls back over the route, and refuses with a code that says whether a retry can succeed. When Studio's design part is down, published apps keep running | Fault injection |
| SUITE-REL-6 | A model call is retried at one level only, in Prism Gateway. No other component retries a model call, and a durable run does not retry a refusal that cannot succeed, such as a spent quota | Fault injection |

### 9.4 Security and tenancy

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-SEC-1 | A tenant is isolated in the application and in the database, by row-level security, on every tenant-owned table of every component | One isolation suite, run against every schema |
| SUITE-SEC-2 | The tenant is bound to the authenticated principal. A tenant named in a header is accepted only when the principal belongs to it, and an unchecked header is refused outside development | Security test |
| SUITE-SEC-3 | The outbound guards of the components refuse the same destinations | Shared test vectors |
| SUITE-SEC-4 | Document content, model output and tool results are treated as data in every component and in Studio's client, never as instructions | Security review |
| SUITE-SEC-5 | Secrets come from one secret provider and never appear in logs, traces, checkpoints, events, usage records or published artefacts, which name them only. A tenant's provider credential is never placed in a model's context | Inspection test |
| SUITE-SEC-6 | The SOC 2 control mapping is kept at suite level, so that an operator has one document to give an auditor | Review |
| SUITE-SEC-7 | Every mandatory dependency has a permissive licence. Releases are signed and ship with a bill of materials | Build gate |
| SUITE-SEC-8 | Studio never uses a permission on a person's behalf that the person lacks. A retrieval is made with the end user's token, so that Prism-RAG applies their access to documents | Security test |

### 9.5 Performance

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-PERF-1 | Running a chat turn through Studio's apps, Prism-Agents, Prism AI Workflow and Prism Gateway adds at most 100 ms at the 95th percentile before the first model token, beyond retrieval | Load test with a simulated model |
| SUITE-PERF-2 | An interactive run starts on the instance that accepted it, without waiting for a dispatcher poll | Latency test |
| SUITE-PERF-3 | A streamed model token reaches the user without being buffered by any layer. Usage is recorded behind the call, never before it returns | Streaming test |

### 9.6 Compatibility and evolution

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-CMP-1 | A suite release names one .NET version and one MAF version, and every component builds and passes against them | A shared probe project |
| SUITE-CMP-2 | The loose seams (S2, S5, S7, S14, and S11 to S13 where they are bound over HTTP) tolerate a difference of one minor version between the components. The tight seams need the same suite release | Compatibility matrix |
| SUITE-CMP-3 | Persisted state can be read across minor versions, so that a rolling upgrade is possible; a published version keeps running after an upgrade | Upgrade test |
| SUITE-CMP-4 | A public interface that is deprecated keeps working for at least 12 months (taken from Prism-RAG) | Policy review |

## 10. Principles

1. **One owner for every concern.** Two components never build the same thing.
2. **Dependencies point down.** Studio uses every component; Prism-Agents uses Prism AI Workflow and Prism-RAG; all of them reach models through Prism Gateway, which uses none of them. Nothing points up.
3. **The frameworks are used, not rebuilt.** Anything shaped like an agent loop or a graph of steps is MAF's. A model is a `Microsoft.Extensions.AI` client, whichever component asks for it.
4. **Design, publish, operate; the engines run.** Studio adds no engine. Publication of immutable artefacts is the only hand-over from a design to a run.
5. **Loose by default, tight by choice.** Components meet over HTTP unless one record of a run, one ledger, or supplying a definition is worth sharing a process.
6. **PostgreSQL is the only mandatory dependency.** Everything else adds capacity.
7. **Each engine is complete on its own, and context is optional.** Studio composes the engines and needs Prism-RAG only for a solution with a context layer. The suite adds no installer.
8. **Conventions are tested.** What the suite contract says, a conformance kit checks.
9. **One way to do each thing.** One error model, one configuration mechanism, one health contract, one audit shape, one path to a model, one console.
10. **Untrusted by default.** Content, model output and tool results are data.

## 11. Today and the target

| Concern | Today, 2026-12-30 | Target | Closed by |
|---|---|---|---|
| Product experience | Prism AI Studio's. Prism-RAG has no web client, canvas, assistants or channels | Prism AI Studio | The move of the experience to Studio (Prism-RAG's RG-17; Studio's plan): made. Studio's web client is built new, by the owner's decision of 2026-12-25 |
| Identity | Studio's accounts and workspaces. Prism-RAG holds keys and grants, and no user | Studio's, or the host's | RG-18; Studio's phase T4: made |
| Durable run hosts | One: Prism AI Workflow. Prism-RAG's built-in host is deleted | One: Prism AI Workflow | Prism-RAG drops its host and runs no workflow (RG-5, RG-24): made |
| Agent runtimes | One: Prism-Agents, built and in review. Prism-RAG's is gone from it | One: Prism-Agents | Prism-RAG's runtime leaves it: made. Agentic retrieval through S15: Prism-Agents' part is not built |
| Model gateways | One: Prism Gateway, used by every component. Prism-RAG's own is deleted | One: Prism Gateway | Prism-RAG obtains its models from the gateway (RG-10, RG-11): made |
| Approval stores | One: Prism AI Workflow | One: Prism AI Workflow | Prism-RAG's approval records leave with the canvas: made |
| Sandboxes | One: Prism-Agents'. Prism-RAG's is deleted | One: Prism-Agents | Prism-RAG's leaves it (RG-4): made |
| Audit trails | Several: Prism-Agents' chain per tenant, Prism AI Workflow's store, Prism Gateway's sink. Prism-RAG's global chain is deleted: it writes its events to a sink the host supplies | One trail per deployment | Prism-Agents' store, which the others write into (RG-7) |
| Consoles | Studio's console for the suite, built; Prism AI Workflow, Prism-Agents and Prism Gateway keep theirs. Prism-RAG has none | One for the suite, in Studio; each component keeps its own for use alone | Studio's phase T11: made |
| Outbound guards | Three | Three, held to the same vectors | The conformance kit |
| Tenant settings for row-level security | Prism-Agents proposes one pair of session settings; Prism AI Workflow uses its own | One pair | The suite contract, once agreed |
| .NET and MAF versions | All five on .NET 11. Studio, Prism-Agents and Prism AI Workflow on MAF 1.29.0; Prism-RAG no longer references MAF | One .NET version (.NET 11) and one MAF version per suite release | The release train. Prism-RAG moved with its change |
| Suite deployment assets | Studio's three profiles (`products/Prism-Studio/deploy`: minimal, standard and scale); each component's own assets; and `deploy/`, which runs every component on one machine from the sources, since nothing is released | One set for three profiles, around Studio's host | Studio's phase T12: made |

## 12. Risks and decisions

### 12.1 Risks

| Risk | Why it matters | Mitigation |
|---|---|---|
| MAF moves fast | A minor release about every ten days. The components must move together, and Prism AI Workflow's adapter for MAF executors still forwards five lifecycle hooks by reflection at 1.29.0 | One release train, one shared probe that fails the build when MAF changes underneath; it compiles Studio's uses of the components too |
| The lower layers are dependencies of everything above | A defect or a delay in Prism Gateway or Prism AI Workflow stops the releases above them, and Studio depends on four components, none of which is released | They release first on the train. Every use of a component by Studio is behind a plane or a source |
| The carve-out of Prism-RAG is large | About 44,000 lines and the whole web client move to Studio, and 21,600 are deleted, while Prism-RAG's own release is undecided | The as-built tree is tagged as a fixed point (RG-14), and the moved suites are the acceptance test on both sides. *Revised 2026-12-30:* the carve-out is made, and Prism-RAG's release is decided: its first release is the context layer (section 12.2, decisions 12 and 16). The web client was not moved: Studio's is built new, by the owner's decision of 2026-12-25 |
| Studio becomes the place where everything is added | The top layer is the easiest place to put a feature | Principle 4, and Studio's architecture test that refuses an engine in its code |
| Edge cases of durable approvals | A request raised again by a replayed superstep gets a new identity; a resumed port approval that never finished was seen once in about 4,000 runs under load | Recorded for Prism AI Workflow; Prism-Agents has interim measures, marked in its code |

### 12.2 Decisions

**Taken by the owner on 2026-12-22**

1. Prism-Agents is built by extraction from Prism-RAG's agent runtime, after Prism-RAG 1.0 has shipped as built.
2. Prism-RAG adopts Prism AI Workflow as its default host after release 1.0. The built-in host of ADR-028 is retired after one release that offers both, and a new decision record replaces ADR-028.
3. The names of the suite contract go into Prism-RAG before its release 1.0, while a change is still free: the metric and configuration prefixes, the tenant claim, and the trace context on outgoing calls.
4. The layering of section 1 is accepted in full: dependencies point down only. Decisions 1 to 3 rest on it.
5. The suite contract of section 6 stands as a whole, and a conformance kit keeps the products to it, not a shared library.
6. Prism AI Workflow moves from MIT to Apache-2.0, so that the products share one licence. The repository has made the change, and it takes effect with release 1.0.0.

**Taken by the owner on 2026-12-22, after the six above**

7. Model access is a component of its own, Prism Gateway, beneath the products and shared by all of them (Prism Gateway's decision G1; Prism-Agents' decision D14).

**Taken by the owner on 2026-12-23**

8. Every component of the suite targets .NET 11.
9. PostgreSQL is the SQL backend of the suite and the default of every shipped host. A library may keep an in-memory fallback.

Decision 1 was narrowed on 2026-12-23: Prism-Agents is built against Prism-RAG's current code without waiting for its release 1.0, and each extracted part is checked again when that release is made.

**Taken by the owner on 2026-12-24**

10. The experience of the suite is a product of its own, Prism AI Studio, above the other four. It provides the canvas on which RAG, agents and multi-agent orchestration are designed, with a visual interface and no code (Studio's decision S1).
11. A solution is complete with or without a context layer. Nothing in Studio requires Prism-RAG (Studio's decision S2).

Decisions 10 and 11 change what decisions 2 and 4 rest on: the canvas and its pipelines leave Prism-RAG, so Prism-RAG no longer needs a workflow host, and the layering of section 1 is now the five-component one. Decision 2 was open again as decision 3 of the Prism-RAG change document, until decisions 12 and 16 below.

**Taken by the owner on 2026-12-26**

12. The first release of Prism-RAG is the context layer. The platform as built is tagged as the fixed point, `prism-rag-platform-fixed-point`, and is not released under this name. The owner asked on 2026-12-26 for the context-layer plan to be built, which Prism-RAG's records take as this decision (its [implementation status](../../products/Prism-RAG/design/implementation/STATUS.md), section 2, and its [ADR-R13](../../products/Prism-RAG/design/design/10-architecture-decision-records.md)). It was open question 1 of this section, and decision 1 of the [Prism-RAG change document](../design-changes/prism-rag-changes.md).

**Taken by the owner on 2026-12-28**

13. Studio's positions S3 to S10 of its [requirements](../Prism-Studio/product/requirements/system-requirements.md), among them Studio as the suite's identity (S6) and its one console (S7), which answers the simplification plan's open SU-7. They were open question 3 of this section.

**Taken by the owner on 2026-12-29**

14. The suite has one version and one tag: every component carries version 1.0.0, under the repository's tag `v1.0.0` (recorded in Prism-RAG's [implementation status](../../products/Prism-RAG/design/implementation/STATUS.md), work package C7.6).

**Stated by the owner on 2026-12-30**

15. Nothing is released: not the suite, and not any of its five components. Version 1.0.0 in the sources and the tag `v1.0.0` name the version being prepared, and neither is a release. Prism Flowline, Prism AI Workflow's predecessor, was published up to 1.1.1.
16. Prism-RAG's change into the context layer is a decision taken before release. Prism-RAG was first built as a whole platform. Before anything was released, the owner decided that Prism-RAG is the suite's context layer and that its experience belongs to Prism AI Studio. The change is made in the code: all 58 work packages of its plan are done ([implementation status](../../products/Prism-RAG/design/implementation/STATUS.md)). No Prism-RAG was released as the platform, so there is no earlier release to migrate from.

Decisions 12 and 16 supersede what decisions 1 to 3 say of Prism-RAG's release 1.0:

- **Decision 1** stands as narrowed on 2026-12-23, without its condition: no Prism-RAG 1.0 ships as built, so Prism-Agents and Prism Gateway do not wait for one, and what they extracted is checked against the fixed point's tag and not at a release.
- **Decision 2** is superseded. It spoke of Prism-RAG after a release 1.0 as built, which is not made. As the context layer Prism-RAG runs no workflow: its built-in host is deleted, it adopts no other, and its ADR-R03 replaces ADR-028.
- **Decision 3** stands and is made: the names of the suite contract are in Prism-RAG, before any release.

The change document also listed its decisions 3 to 9 for the owner: dropping the workflow host, the departure of users and workspaces, templates without a graph, the MySQL path, the outbound guards, the answer operation, and the product's name. They were open question 2 of this section. Each is made in the code as that document assumed, under decision 16. The repository holds no separate record of the owner's word on each of them.

**Still open**

1. **Prism Gateway's release line.** Whether it has a release line of its own, or ships only on the suite's train (its open question 1). Decision 14 gives it the suite's version and tag for 1.0.0; nothing is recorded for later versions.

The [simplification plan](../design-changes/prism-suite-simplification-plan.md), draft 0.4, orders the work for four components and has not been revised for Studio; the Prism-RAG change document, section 8, lists what it changes there. Both were revised on 2026-12-30 for decisions 15 and 16.

## 13. Sources

- Prism AI Studio: [README](../Prism-Studio/README.md), [system requirements](../Prism-Studio/product/requirements/system-requirements.md), [architecture](../Prism-Studio/architecture/prism-studio-architecture.md) and [implementation status](../Prism-Studio/implementation/STATUS.md).
- Prism-Agents: [system requirements](../Prism-Agents/product/requirements/system-requirements.md), [architecture](../Prism-Agents/architecture/prism-agents-architecture.md) and [implementation status](../Prism-Agents/implementation/STATUS.md).
- Prism AI Workflow: [README](../../products/Prism-Workflow/README.md), [wiki](../../products/Prism-Workflow/docs/wiki.md), [changelog](../../products/Prism-Workflow/CHANGELOG.md) and its [change document](../design-changes/prism-ai-workflow-changes.md).
- Prism-RAG: the context-layer [design set](../../products/Prism-RAG/design/README.md), [architecture](../../products/Prism-RAG/design/architecture/prism-rag-architecture.md) and [implementation status](../../products/Prism-RAG/design/implementation/STATUS.md); the [change document](../design-changes/prism-rag-changes.md), draft 0.3; the platform as built: [README](../../products/Prism-RAG/README.md), architecture overview (`docs/design/01-architecture-overview.md` of the platform, at the tag `prism-rag-platform-fixed-point`), non-functional requirements (`docs/product/03-non-functional-requirements.md` of the platform, at the tag `prism-rag-platform-fixed-point`) and implementation status (`docs/implementation/STATUS.md` of the platform, at the tag `prism-rag-platform-fixed-point`).
- The fixed point of the Prism-RAG platform as built (RG-14): the annotated tag `prism-rag-platform-fixed-point` (commit `3c02b3e1`, 2026-12-26), never released. `products/Prism-RAG/Prism-RAG/build/fixed-point.ps1` rebuilds from it the archive of every conformance kit, the model gateway's tests, the sandbox escape tests and the outbound guard's vectors, with a SHA-256 manifest: the one source that Prism Gateway's, Prism-Agents' and Prism AI Studio's parity work names.
- Prism Gateway: [README](../../products/Prism-Gateway/README.md), [system requirements](../Prism-Gateway/product/requirements/system-requirements.md), [architecture](../Prism-Gateway/architecture/prism-gateway-architecture.md) and [implementation status](../Prism-Gateway/implementation/STATUS.md).
- The dependencies between components in section 4 are those of the project and package references in each component's source on 2026-12-24 and 2026-12-25, and, for Studio and Prism-RAG's change, of their architecture documents. The states dated 2026-12-30 are from each component's implementation status and source on that day.
