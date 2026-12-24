# Prism AI Suite: Strategic Product Architecture

| | |
|---|---|
| Status | Draft 0.4. Revised for four components: Prism Gateway joins the suite beneath the three products, and the seams and the state of each component are those of the code on 2026-12-24. The owner took nine decisions; two questions are open at suite level (section 12.2) |
| Date | 2026-12-24 |
| Covers | Prism-RAG, Prism-Agents, Prism AI Workflow and Prism Gateway |
| Companions | [Simplification plan](../design-changes/prism-suite-simplification-plan.md); the change documents for [Prism AI Workflow](../design-changes/prism-ai-workflow-changes.md) and [Prism-RAG](../design-changes/prism-rag-changes.md) |

## 1. Summary

The Prism AI suite is four .NET components. Three are products built on Microsoft Agent Framework (MAF), and the fourth, Prism Gateway, is the one path from any of them to a language model. They stack into four layers, and each layer has one job.

| Layer | Component | Its job |
|---|---|---|
| Knowledge and experience | Prism-RAG | Know what the organisation's content says, and give people a place to use it. |
| Agents | Prism-Agents | Decide what an agent may do, and record what it did. |
| Runs | Prism AI Workflow | Keep work alive across restarts, waits and approvals. |
| Model access | Prism Gateway | Reach any model under one set of rules, and account for every call. |

Each product is useful alone, and Prism Gateway comes with every product that calls a model. Together, a higher layer uses the layers below it through a few named seams, and dependencies point one way: Prism-RAG uses Prism-Agents, Prism-Agents uses Prism AI Workflow, and all three reach models through Prism Gateway, which depends on none of them.

The suite is designed for the person who operates it. A deployment has one mandatory dependency (PostgreSQL), one identity and tenant model, one durable run host, one approval queue, one model ledger, one audit trail and one telemetry pipeline. Section 7 states these as commitments and section 9 as requirements.

That is the target. Today the components overlap in Prism-RAG, which was built before the others and still has its own agent runtime, model gateway and run host. Section 11 lists the gaps, and the [simplification plan](../design-changes/prism-suite-simplification-plan.md) and the change documents close them.

![Prism AI suite at a glance: Prism-RAG on top of Prism-Agents on top of Prism AI Workflow on top of Prism Gateway, connected by seams S1 to S10, with the suite contract crossing every seam and a shared foundation underneath](images/prism-suite-overview.svg)

*Figure 1. The suite at a glance. Who uses each layer (left), what each layer owns (centre), the seams of section 4 (arrows), the suite contract of section 6 (right), and the foundation and operating model of section 7 (bottom).*

### 1.1 The suite as a whole

The Prism AI suite gives a .NET organisation AI that it runs on its own infrastructure and can hold to account: answers that cite their sources, agents whose every action is bounded and recorded, model use that is metered and capped, and work that survives restarts and waits for people. It needs PostgreSQL and a model endpoint, hosted or local, and nothing else.

Before an organisation lets AI act on its behalf, it asks four questions: what did the system know, what was it allowed to do, who approved it, and can that be shown afterwards? Each component answers part of this, and the suite answers all of it. Prism-RAG says what the content says and where. Prism-Agents decides what an agent may do and records what it did. Prism AI Workflow keeps the work alive and asks a person when policy says so. Prism Gateway decides which model a call may use and records what it cost. Afterwards, an answer leads back to its citations, an action to its approval, and a run to its model calls and their cost (section 8.5).

Four components become a suite because they share what an operator and an auditor care about: one tenant, one run identifier and one trace across every component, one approval queue, one model ledger, one audit trail and one database. The person who runs it sees one system with one of each thing (section 7), not four components side by side.

### 1.2 Each component on its own

Each product is complete without the others (principle 6). A feature that needs an absent product is switched off with a clear message, and nothing else fails (SUITE-OPS-8).

| Used alone | What it offers | What the user brings | How it runs |
|---|---|---|---|
| Prism AI Workflow | Durable business processes, with or without AI: runs that survive restarts, approval gates with quorum, deadlines and segregation of duties, approvals raised from inside a step, triggers on events between services, an event history for each run, and an operator console. Workflows are written in C# or as a JSON document. A model node reaches its model through Prism Gateway | Identity: the tenant comes from the authenticated caller | A library in the user's own service, or the reference host. Its stores are PostgreSQL or SQL Server, and PostgreSQL alone suffices for several replicas |
| Prism-Agents | Governed agents in a .NET application: limits, budgets and loop control, tools and MCP connections under policy, a code sandbox, guardrails, approvals of tool calls, tenant policy and quotas, an audit record, and a kit to test and evaluate agents. Model access comes from Prism Gateway, which it carries | Knowledge, the end-user interface and authentication | An embedded library. With its in-process host and in-memory stores it needs only a model provider; runs are then not durable. An optional server package exposes runs over HTTP, with an operator console |
| Prism-RAG | A knowledge platform: connectors and ingestion, retrieval that cites its sources, memory, assistants, search apps, a visual canvas, a web client, workspaces and roles, and REST, OpenAI-compatible and MCP interfaces | Documents and data sources | A self-hosted platform: API, workers, web client and command line |
| Prism Gateway | Model access for any .NET code: providers and connections, a tenant's own credentials, a catalogue with capability checks, routes and defaults, retry, fallback and rate limits, usage and cost for every call, quotas and a ledger. An optional host serves models over HTTP in OpenAI's form, with an operator console | Provider credentials | An embedded library, with in-memory stores, none, or PostgreSQL; or its own host |

Prism-RAG is never quite alone. In the target it carries Prism-Agents, Prism AI Workflow and Prism Gateway inside it as libraries, so installing Prism-RAG installs every layer: an organisation that wants cited answers gets the whole suite in one install, and never has to assemble it.

### 1.3 Two products together

| Together | What the pair adds | Seam |
|---|---|---|
| Prism-Agents and Prism AI Workflow | Durable, governed agents inside the user's own application. Each agent run is a Prism AI Workflow instance: it survives a restart at any step, a tool call that policy holds waits in the same approval queue as the steps of business workflows, and operators see agent runs in the same records. PostgreSQL is still the only service needed besides a model provider. A step of a business workflow can itself be a governed agent | S1 and S6, tight |
| Prism-Agents and Prism-RAG | Agents in the user's application that know what the organisation's content says: retrieval with citations, and memory, over Prism-RAG's API or MCP server. The application keeps its own interface | S2, loose |
| Prism AI Workflow and Prism-RAG | Business processes that ask for cited evidence before a step decides or a person approves. In the other direction, Prism-RAG runs its ingestion and compilation pipelines on Prism AI Workflow | S5, loose; S4, tight |

Prism Gateway is not a pair of its own, because every product that calls a model already uses it: Prism-Agents always (S8), Prism AI Workflow when a workflow has a model node (S9), and Prism-RAG in the target (S10). What two products add is that, in one process, they share one registration of the gateway: one set of connections, one price table, one ledger and one quota for each tenant across both.

### 1.4 All together

With all four, Prism-RAG is the front door, Prism-Agents decides what each agent may do, Prism AI Workflow keeps each run alive, and Prism Gateway carries every model call. Section 5 follows one request through them. An employee asks an assistant a question. The agent retrieves passages with their sources, and the model, reached through Prism Gateway, asks for a tool call that policy says a person must approve. The run parks without holding a process, the approver decides in the same queue as every other approval, and the run resumes from its checkpoint and answers with citations. One tenant, one run identifier and one trace connect all of it, and the run's model calls and their cost are in the one ledger.

An agent behaves the same wherever it runs: in a Prism-RAG assistant, as a step of a business workflow, or in a developer's own application. The operator runs one container with PostgreSQL in the Minimal profile, and scales out to separate roles without changing components. There is one backup, one audit trail with one export, one dashboard pack and one tested release of all four. An auditor can start from any answer, action or run and walk back to its causes.

### 1.5 Start with one, grow into the rest

The seams are named and the contract is shared, so a second product is designed to join the first without a migration: it uses the same tenant identifier, the same database with a schema of its own, the same telemetry names, and the same registration of Prism Gateway.

| Starting point | First step | Next steps |
|---|---|---|
| Several model providers under one budget | Prism Gateway | Prism-Agents when calls become agents; Prism AI Workflow when they become steps of a process |
| A business process that must not lose its place | Prism AI Workflow | Prism-Agents when a step should be done by an agent; Prism-RAG when a step needs cited evidence |
| An AI feature in a .NET application | Prism-Agents, in process | Prism AI Workflow when runs must survive restarts or wait for approval; Prism-RAG when agents need the organisation's knowledge |
| Cited answers for the people of an organisation | Prism-RAG | Nothing to add: the agent, run and model layers come with it |

This is the target, and on 2026-12-24 most of it is built but nothing is released. Prism Gateway is built as 1.0.0-alpha.1. Prism AI Workflow has made the suite's changes (FL-1 to FL-13) for its release 1.0.0, and Prism Flowline 1.1.1 is still its latest published release. Prism-Agents is built and in review, on Prism Gateway and Prism AI Workflow. Prism-RAG is built and waiting for its release 1.0, with an agent runtime, model gateway and run host of its own. The last combinations arrive as Prism-RAG adopts the other three after its release 1.0 (section 11).

## 2. The four components

### 2.1 At a glance

| | Prism AI Workflow | Prism-Agents | Prism-RAG | Prism Gateway |
|---|---|---|---|---|
| The question it answers | Did this process run, who approved each step, and what happens if a server dies halfway? | What may this agent do, with which tools and budget, for which tenant, and what did it do? | What does our content say, and where exactly does it say it? | Which model may this call use, for which tenant, what did it cost, and what happens when the provider fails? |
| Typical user | Developers of business processes, operators, approvers | Developers who put agents into a .NET application; operators and tenant administrators | Knowledge engineers, assistant builders, end users, administrators | Developers of the other three and of any .NET application; operators who set connections, prices and quotas |
| Ships as | A library, a reference host and an operator console, as the NuGet packages `PrismAI.Workflow.*` | Libraries, an optional server package with an operator console, and a command-line tool, as the NuGet packages `PrismAI.Agents.*` | A self-hosted platform: API, workers, web client, command line; its SDK and client as the NuGet packages `PrismAI.RAG.*` | Libraries, an optional host with an operator console, and the `prism-gateway` tool, as the NuGet packages `PrismAI.Gateway.*` |
| Useful alone when | A process needs durability, approval gates or event triggers, with or without AI | An application needs governed agents, and has its own knowledge and its own UI | An organisation wants cited answers from its documents | Code needs several providers under one policy, with usage, cost and quotas |
| Licence | Apache-2.0 from release 1.0.0 (section 12.2, decision 6); Prism Flowline's releases stay MIT | Apache-2.0 | Apache-2.0 | Apache-2.0 |
| State on 2026-12-24 | Release 1.0.0 built with the suite's changes FL-1 to FL-13, on .NET 11 and MAF 1.29.0; not released. Latest published: Prism Flowline 1.1.1 | Built: of 96 work packages, 11 done and 83 in review; not released | 131 work packages: 19 done, 112 in review; release 1.0 not yet published; on .NET 10 and MAF 1.28 | Built as 1.0.0-alpha.1: of 62 work packages, 45 done and 13 in review; not released |

### 2.2 Prism AI Workflow: the run layer

**Purpose.** Run a workflow as a durable, observable instance that survives a restart and can wait for a person or an event for as long as it takes.

**Owns**

- The life of a run: the lease, the checkpoints, resumption on any instance, retries, cancellation, yield at a superstep boundary, and graceful drain.
- Approvals: who may approve, how many must agree, by when, what happens on expiry, escalation, segregation of duties, tenant policy with floors that a tenant cannot lower, approvals raised from inside a node, and the approval queue.
- The event history of each run, and its live stream.
- Triggers and waits on business events between services.
- The operator's view of runs: suspend, resume, cancel, rerun, inspect, erase.
- Authoring of business workflows, in C# or as a JSON document.

**Does not own**

- What an agent may do inside a step. That is Prism-Agents, whose agent node a workflow can use.
- Model access. Its model node asks Prism Gateway for a client, and reads the call's usage and cost from the response.
- Knowledge. That is Prism-RAG.
- Identity. It takes the tenant from the authenticated caller.
- An interface for end users.

### 2.3 Prism-Agents: the agent layer

**Purpose.** Let a developer define an agent and trust what it does: bound in cost and steps, limited to the tools and data its tenant allows, and fully recorded.

**Owns**

- The agent definition and the controls on its loop: limits, budgets over a tree of runs, loop detection.
- What belongs to a run around each model call: the step journal that makes a step repeatable, the agent's models and fallback models, its deadline and its budget.
- Tools: registration, MCP connections, risk classes, policy, the outbound network guard.
- The code sandbox: providers, the executor and the image.
- Guardrails on input, output and tool calls.
- Tenant policy and quotas for agents.
- The audit record of what an agent did.
- The testing and evaluation toolkit for agents.
- An optional HTTP form of runs, and an operator console for approvals, questions, runs and tenants.

**Does not own**

- Model access: providers, connections, retry, usage, cost and the quotas for tokens and cost. It asks Prism Gateway for a client at every step.
- Durable execution and approval mechanics. It defines a run-host port and uses Prism AI Workflow behind it.
- Retrieval, ingestion or memory. It consumes Prism-RAG's context layer.
- Authentication. The host application authenticates, and Prism-Agents authorises.
- An end-user interface or an agent builder.

### 2.4 Prism-RAG: the knowledge and experience layer

**Purpose.** Turn an organisation's documents and data sources into governed, searchable knowledge, and give people assistants, search and agents on top of it, with every answer citing its source.

**Owns**

- Content: connectors, ingestion, document intelligence, chunking and indexing.
- Retrieval with citations, memory, and knowledge compilation. Together these are the context layer.
- The product experience: chat assistants, search apps, the visual canvas, the web client, channels.
- Workspaces, users, roles and API keys. When the suite runs as a platform, this is its identity.
- The public interface: the REST API, the OpenAI-compatible API and the MCP server.

**Does not own, in the target**

- The agent runtime: tool governance, sandbox, guardrails. That is Prism-Agents.
- Durable run hosting and approval mechanics. That is Prism AI Workflow.
- Model access, usage and cost. That is Prism Gateway. A workspace's provider instances become the gateway's connections through a connection source, and its screens stay.

Today Prism-RAG contains all three, because it was built before the other components existed. The owner has decided that it adopts them after release 1.0, and the [Prism-RAG change document](../design-changes/prism-rag-changes.md) says how.

### 2.5 Prism Gateway: the model access layer

**Purpose.** Be the one path from a Prism component to a language model: a caller asks for a model, a route or a default, and receives an ordinary `IChatClient`, `IEmbeddingGenerator` or reranker, with policy, resilience and accounting behind it.

**Owns**

- Providers: Anthropic, OpenAI and endpoints that speak its protocol, and Ollama, each in a package; a third party can add one.
- Connections and credentials: a deployment's connections, a tenant's own credentials, and connections that a host supplies.
- The catalogue: what each model is and can do, checked before a provider is called; routes and defaults.
- The call pipeline: retry at one level, fallback over a route, timeouts and a deadline, rate limits with an interactive and a background lane.
- Accounting: one usage record for each call, cost from a price table, one ledger for the deployment, quotas for each tenant.
- An optional HTTP form in OpenAI's shape, management routes, an operator console and a command-line tool.

**Does not own**

- The agent loop, tool calling and its policy, guardrails, approvals. That is Prism-Agents.
- Retrieval, ingestion and prompt templates. That is Prism-RAG.
- Durable workflows. That is Prism AI Workflow.
- Identity. The tenant is an argument of every request, which the host takes from the authenticated caller.

It is built on `Microsoft.Extensions.AI` alone, and depends on no other component and not on MAF. That is what lets all three products share it.

## 3. One owner for every concern

A concern has one owner. The other components reach it through the owner's interface and do not build their own.

| Concern | Owner | How the others use it | Today |
|---|---|---|---|
| Durable runs: leases, checkpoints, resumption | Prism AI Workflow | Prism-Agents through its run-host port; Prism-RAG through its workflow host port | Prism-RAG also has a built-in host on PostgreSQL |
| Approvals and the approval queue | Prism AI Workflow | Tool-call approvals of Prism-Agents, raised from inside the agent's step; approval nodes of the Prism-RAG canvas | Prism-RAG also persists approval requests of its own |
| Run event history and live stream | Prism AI Workflow | Projected to the public events of each product | Prism-RAG also keeps run events |
| Events between services | Prism AI Workflow | Published and awaited by workflows | Prism-RAG has an internal outbox, which stays internal |
| Agent loop controls and budgets | Prism-Agents | Prism-RAG's assistants and agent nodes; Prism AI Workflow's agent node | Prism-RAG has its own |
| Model access: providers, connections, routes, retry, fallback | Prism Gateway | Prism-Agents asks for a client at every step; Prism AI Workflow's model node; Prism-RAG supplies a workspace's provider instances as connections | Prism-Agents and Prism AI Workflow use it. Prism-RAG has a model gateway of its own |
| Usage, cost and quotas for models | Prism Gateway | Each component reads usage from the response; Prism-RAG's usage screens read the ledger | Prism-RAG keeps its own usage. Prism AI Workflow's price table is obsolete |
| Tools, MCP client, tool policy | Prism-Agents | Prism-RAG's tool catalogue is the screen in front of it | Prism-RAG has its own |
| Code sandbox | Prism-Agents | Prism-RAG's code nodes and tools | Prism-RAG has a sandbox port, two providers and an executor host |
| Guardrails | Prism-Agents | Prism-RAG | Prism-RAG has its own |
| Outbound network guard | Prism-Agents; Prism AI Workflow keeps one for its own nodes | Prism-RAG; Prism Gateway checks a connection's endpoint through the guard its host supplies | Three implementations |
| Audit trail | Prism-Agents holds the store; Prism AI Workflow and Prism Gateway write into it through their audit interfaces | Prism-RAG writes platform events into the same trail | Several mechanisms; Prism-RAG's is built and hash-chained, Prism-Agents' is chained per tenant |
| Knowledge, retrieval, citations, memory | Prism-RAG | Prism-Agents over the API and MCP server; Prism AI Workflow over the API | One owner already |
| Product experience for end users | Prism-RAG | — | One owner already |
| Operator screens | Each component for its own records | Prism-Agents' console lists tool-call approvals from Prism AI Workflow's queue; the Prism-RAG web client links to the consoles | Three consoles and a web client. Whether to bring them together is open (section 12.2) |
| Identity, and tenant as workspace | Prism-RAG when the suite runs as a platform; otherwise the host application | Prism AI Workflow, Prism-Agents and Prism Gateway take the tenant from the authenticated principal | The components agree on a string identifier and a `tenant_id` claim |
| Evaluation | Prism-Agents for agent behaviour; Prism-RAG for retrieval quality | — | No overlap |
| Workflow formats | MAF's declarative format for interchange | Prism AI Workflow's JSON document and Prism-RAG's canvas stay as authoring formats | Three formats; no fourth is to be added |

## 4. Where the components meet

Ten seams connect the components. A seam is either tight (one process, one release) or loose (HTTP, independent versions). Loose is the default, and tight is chosen where one record of a run, or one ledger, is worth the coupling.

| # | From and to | What crosses | Contract | Coupling | State on 2026-12-24 |
|---|---|---|---|---|---|
| S1 | Prism-Agents to Prism AI Workflow | Durable runs, and approvals of tool calls | The run-host port, with Prism AI Workflow embedded as a library (`PrismAI.Agents.PrismWorkflow`) | Tight | Built, in review. The eight gaps FLW-1 to FLW-8 closed with Prism AI Workflow's FL-1 to FL-13; edge cases found since are open in Prism AI Workflow, with interim measures in Prism-Agents |
| S2 | Prism-Agents to Prism-RAG | Knowledge and memory for an agent | REST API with its .NET client `PrismAI.RAG.Client`; MCP server (`PrismAI.Agents.PrismRag`) | Loose | Built, in review, against Prism-RAG's current code. Routes that Prism-RAG lacks (metadata search, forgetting a user, an end user's own token) have interim measures |
| S3 | Prism-RAG to Prism-Agents | Prism-RAG's assistants and canvas agents run on the agent runtime | Library, in process | Tight | Decided for after Prism-RAG 1.0 (RG-3). Not started: the trial branch needs Prism-RAG on .NET 11 and MAF 1.29 |
| S4 | Prism-RAG to Prism AI Workflow | Ingestion, compilation and other pipeline runs | Prism-RAG's workflow host port | Tight | Built in Prism-RAG as an optional provider (ADR-028). It becomes the default after release 1.0 (RG-5), on the PostgreSQL stores Prism AI Workflow now ships (RG-15) |
| S5 | Prism AI Workflow to Prism-RAG | A business workflow asks for cited evidence | REST API with an API key | Loose | Works today for the routes that exist |
| S6 | Prism AI Workflow to Prism-Agents | A step of a business workflow is a governed agent | An agent bound as a workflow node (`AgentNode`). The node type ships in a Prism-Agents package, so the dependency still points down | Tight | Built, in review |
| S7 | An agent to Prism AI Workflow | An agent hands a decision to a business process | A tool that starts or signals a workflow over Prism AI Workflow's HTTP API | Loose | Target. No work is planned yet |
| S8 | Prism-Agents to Prism Gateway | A model client for each step, tagged with the run, session, agent and step, with the run's remaining time as the deadline and the agent's fallback models | `IModelGateway`, in process. `PrismAI.Agents.Abstractions` references `PrismAI.Gateway.Abstractions`, and the host adds the engine and its providers | Tight | Built, in review, on Prism Gateway 1.0.0-alpha.1 |
| S9 | Prism AI Workflow to Prism Gateway | A model client for each call of a model node, tagged with the instance, the node and the workflow; usage and cost back on the response | `IModelGateway`, in process. The core package references `PrismAI.Gateway.Abstractions` only | Tight | Built (FL-6), not released. The obsolete resolver path stays for one major version |
| S10 | Prism-RAG to Prism Gateway | Chat, embedding and reranking models; a workspace's provider instances as connections; usage for its screens | `IModelGateway` and a connection source, in process | Tight | Target, after Prism-RAG 1.0 (RG-10, RG-11) |

Prism Gateway's optional host, which serves models over HTTP in OpenAI's form, is not a seam between components. It is for callers that are not .NET code, or for one point of egress.

Three things cross every seam and are not seams themselves: the tenant, the trace and the audit record. Section 6 fixes how each is carried.

## 5. A request, end to end

An employee asks an assistant a question. The assistant needs knowledge and one tool call that policy says a person must approve.

![Sequence of a request: the employee asks Prism-RAG, Prism-Agents runs the agent on a Prism AI Workflow instance, every model call passes Prism Gateway, the run parks for approval and resumes, and the answer returns with citations](images/prism-suite-request.svg)

*Figure 2. A request, end to end. The numbers are the twenty steps referred to below.*

One tenant, one run identifier and one trace run through all twenty steps. Every model call passes Prism Gateway, which applies the tenant's routes and quotas, retries or falls back when a provider fails, and records the call's usage and cost against the tenant and the run. The approver sees the request in the same queue as the approvals of business workflows. The run survives a restart at any step after the third.

## 6. The suite contract

The components stay consistent through a short written contract, not through a shared library. Each component implements it, and a conformance kit tests it. A shared code base would cost more to version than these conventions cost to keep.

| Topic | Convention |
|---|---|
| Tenant | One identifier. Prism-RAG's workspace id is the tenant id in Prism AI Workflow, Prism-Agents and Prism Gateway. It is bound to the authenticated principal: it comes from a `tenant_id` claim, or the caller chooses it among the workspaces the principal belongs to. A tenant header that is not checked against the principal is accepted in development only. |
| Run identifier | One identifier for a run in every component. It is the idempotency key of the Prism AI Workflow instance, and a tag on each of the run's model calls in Prism Gateway's ledger. |
| Trace context | The W3C `traceparent` header travels on every HTTP and MCP call between components. It is stored with the instance when a run parks, and resumed work links back to it. |
| Telemetry names | Service namespace `prism`. Service names `prism-rag`, `prism-agents`, `prism-workflow`, `prism-gateway`. Attributes `prism.tenant.id`, `prism.run.id`, `prism.session.id`. The OpenTelemetry generative AI conventions for model and tool spans. Metric names start with `prism.<component>.` |
| Audit record | One shape: tenant, actor, action, target, outcome, time in UTC, run id, trace id, and a hash that covers the previous record. Content is referred to by hash and not copied. |
| Outbound guard | The same refusal rules and the same test vectors in every component: loopback, private, link-local and cloud metadata addresses are refused unless allow-listed, and every redirect is checked. |
| Health | `/health/live` and `/health/ready` on every host. Readiness reflects required dependencies only. |
| Configuration | .NET configuration with keys under `Prism:<Component>:`, such as `Prism:Workflow:`, `Prism:Agents:` and `Prism:Gateway:`. Settings are validated at start-up, and an error names the setting and the fix. |
| Errors | Problem details with a stable code over HTTP, and a flag that says whether a retry can succeed. Model refusals use Prism Gateway's codes (`model.*`, `quota.*`, `gateway.*`) in every component. |
| Database | One PostgreSQL database per deployment, one schema per component (`prism_workflow`, `prism_agents`, `prism_gateway`, and Prism-RAG's own), row-level security on every tenant-owned table, versioned SQL migrations in each component, applied by its own migrator. The session settings that carry the tenant to row-level security are to be one pair for all components; today they differ (section 11). |
| Time and identifiers | UTC in RFC 3339. Identifiers are time-ordered and opaque. |

## 7. Operating model: one of each

Simplicity for the operator comes from having one of each thing. Each row is a commitment that the components hold between them.

| One | What it means | Delivered by |
|---|---|---|
| Mandatory dependency | PostgreSQL, and a model endpoint. A search store, object storage, a cache and a broker add capacity and are never needed for correctness. | Every component |
| Identity and tenant | One sign-in and one tenant identifier across the suite. | Prism-RAG, or the host application |
| Durable run host | Every durable run, of an agent or a pipeline, is a Prism AI Workflow instance. | Prism AI Workflow |
| Approval queue | A person approves agent tool calls and business workflow steps in one place. | Prism AI Workflow |
| Agent runtime | An agent behaves the same whether it runs in Prism-RAG, in a workflow on Prism AI Workflow or in a developer's own application. | Prism-Agents |
| Model ledger | Every model call of every component is metered in one ledger, priced from one table and held to one quota per tenant. | Prism Gateway |
| Audit trail | One hash-chained trail per deployment, with one export. | Prism-Agents |
| Telemetry pipeline | One OpenTelemetry export, one set of names, one dashboard pack. | The suite contract |
| Configuration model | One mechanism, one key root, validation at start-up. | The suite contract |
| Backup | One PostgreSQL backup, with the file store, restores everything. | Every component |
| Upgrade | A suite release is a tested set of four component versions on one .NET version and one MAF version. | The release train |

### 7.1 Deployment shapes

The suite ships no installer and no platform of its own. It ships deployment assets for three profiles, which are the profiles Prism-RAG already defines.

| | Minimal | Standard | Scale |
|---|---|---|---|
| For | Evaluation, small teams | Most production use | Large corpora, many tenants |
| Processes | One container. Prism-RAG's API with all roles, with Prism-Agents, Prism AI Workflow and Prism Gateway in process | API instances and worker instances; sandbox executors | Each role scaled on its own on Kubernetes |
| Database | PostgreSQL | PostgreSQL, managed or highly available | PostgreSQL, highly available, with a read replica |
| Optional parts | None | Object storage, a cache, a specialised search store | The same, with a broker; Prism Gateway's own host as one point of egress |
| Sandbox | Off, or a local container engine | Container provider with gVisor or Kata Containers | Remote executor pool |

![The Minimal profile: one container with Prism-RAG, Prism-Agents, Prism AI Workflow and Prism Gateway, connected to PostgreSQL with one schema per component, a model endpoint reached through Prism Gateway, and an optional OpenTelemetry collector](images/prism-suite-minimal-profile.svg)

*Figure 3. The Minimal profile.*

A team that uses one product alone has a simpler shape still: Prism AI Workflow or Prism-Agents as a library inside its own service, with Prism Gateway registered beside it when it calls models.

### 7.2 Everyday operations

| Task | The one way to do it |
|---|---|
| Install | Start the profile's assets. The first start applies migrations and creates the first administrator. |
| Upgrade | Move to the next suite release. The migrations run before the new version starts, and a host refuses a schema it does not support. A rolling upgrade works within a minor version. |
| Back up and restore | Back up PostgreSQL and the file store at one point in time. After a restore, parked runs resume. |
| Scale | Add instances. Any instance can resume any run, because leases live in the database, and quotas hold across instances, because their counters do too. |
| Rotate a secret | Change it in the secret provider. It takes effect without a restart. |
| Offboard a tenant | One operation removes the tenant's data from every component and leaves its audit records for their retention period. |
| Find out why a run failed | Open the run by its identifier. Its timeline, trace, approvals, model calls and cost hang off that one identifier. |

## 8. Monitoring and traceability

### 8.1 Identifiers that tie everything together

| Identifier | Names | Links |
|---|---|---|
| Tenant id | A tenant, which is a workspace | Everything below |
| Trace id | One user action | Spans in every component, and log lines |
| Run id | One run | The Prism AI Workflow instance, the Prism-Agents run record, the Prism-RAG run and conversation turn, and the run's usage records in Prism Gateway |
| Session id | One conversation | The runs that share its history |
| Step and tool-call id | One model call, and one tool call it asked for | The model response and its usage record, the tool result, the sandbox execution |
| Approval id | One request for a decision | The tool call or the workflow node, the approvers, the policy version |
| Source ids | Dataset, document, document version and chunk | A citation in an answer |
| Audit record id | One audited fact | The actor, the run and the previous record |

### 8.2 Tracing

- One trace covers a user action from the API request through retrieval, model calls, tool calls and workflow steps, in every component.
- A run that parks for an hour or a week is still one story. The trace context is stored with the instance, and the resumed work links to the trace that started it.
- Model and tool spans follow the OpenTelemetry generative AI conventions, so any backend that understands them shows token use and latency without custom work. Prism Gateway emits the model spans, and Prism-Agents the tool spans.
- Prompt and response content stays out of telemetry unless the operator turns it on.

### 8.3 Signals that say whether the suite is healthy

| Signal | Meaning | Owner |
|---|---|---|
| Answer latency | Time from a question to the first token and to the last | Prism-RAG |
| Retrieval latency and hit rate | How long retrieval takes, and how often it returns nothing | Prism-RAG |
| Ingestion lag | Age of the oldest document that is waiting to be indexed | Prism-RAG |
| Run success rate and duration | Share of runs that complete, and how long they take | Prism AI Workflow |
| Pending age | Age of the oldest run that is waiting for an instance to claim it | Prism AI Workflow |
| Approval wait | Time from a request to its decision, and the share that expire | Prism AI Workflow |
| Model tokens, cost, errors and fallbacks | By tenant, feature, provider and model | Prism Gateway |
| Quota and rate-limit refusals for models | Calls refused because a tenant's quota is spent or a lane is full | Prism Gateway |
| Tool and sandbox failures | By tool, and by sandbox provider | Prism-Agents |
| Agent budget and limit stops | Runs that were stopped or refused by an agent's limit or budget | Prism-Agents |

Dashboards and alert rules for these signals ship as files with the deployment assets: a suite overview, a view for one tenant, and a drill-down for one run.

### 8.4 A timeline that does not depend on the telemetry backend

Every run has a persisted, ordered event history in Prism AI Workflow. It is the user-visible timeline of the run and the source of lifecycle events. It works when no telemetry backend is installed, which the Minimal profile allows.

### 8.5 Audit and lineage

Traceability means that an auditor can start from any result and walk back to its causes.

![Lineage: an answer leads back to citations, chunks, a document version and the source item; an action to its tool call, approval, approvers and policy version; a run to its agent version, model calls and their cost in Prism Gateway's ledger](images/prism-suite-lineage.svg)

*Figure 4. Audit and lineage. Box colours show which component holds each record.*

- **From an answer** to the passages that were supplied, the document version each came from, and the source item.
- **From an action** to the tool call, the approval that allowed it, who approved, and the policy that required approval.
- **From a run** to the agent version, every model call, and what each cost in Prism Gateway's ledger.
- **From a change of settings** to the person who made it.

One audit trail per deployment holds the facts, chained by hash so that a missing or changed record is detectable. Content is referred to by hash, so deleting a conversation leaves the trail intact.

## 9. Suite requirements

These requirements bind the suite as a whole. Each component keeps its own requirements, and nothing here lowers them. Targets marked as taken from Prism-RAG are its published ones. The other numbers are proposals.

### 9.1 Simplicity and operation

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-OPS-1 | The Minimal profile runs all four components in one application container with PostgreSQL and nothing else. | Deployment test |
| SUITE-OPS-2 | From the published assets, an operator reaches a cited answer from an agent that used one approved tool call within 30 minutes. | Timed walkthrough |
| SUITE-OPS-3 | No optional component is needed for correctness. A cache, a broker, object storage and a specialised search store only add capacity. | Deployment test without them |
| SUITE-OPS-4 | The migrations of every component bring the database to the version a suite release needs, from one command. A host refuses to start against a schema that it does not support. | Upgrade test |
| SUITE-OPS-5 | One backup of PostgreSQL and the file store restores the suite. Recovery point 15 minutes, recovery time 2 hours (taken from Prism-RAG). | Restore drill |
| SUITE-OPS-6 | Every setting is documented by generation and validated at start-up, under one key root. | Asset validation |
| SUITE-OPS-7 | One operation removes a tenant's data from every component. | Offboarding test |
| SUITE-OPS-8 | Each product works alone. A suite feature that needs an absent product is switched off with a clear message, and nothing else fails. | Tests of each product alone |

### 9.2 Monitoring and traceability

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-OBS-1 | One trace spans a user action across the components, including across a durable wait. | Trace-shape test |
| SUITE-OBS-2 | Every span, log line, run event, usage record and audit record carries the tenant id, and the run id where there is one. | Inspection test |
| SUITE-OBS-3 | Every run has a persisted timeline that needs no telemetry backend. | Functional test |
| SUITE-OBS-4 | Dashboards and alert rules for the signals of section 8.3 ship with the deployment assets. | Asset review |
| SUITE-OBS-5 | From an answer, its sources can be listed; from an action, its approval; from a run, its model calls and cost. Each is one documented query. | Lineage test |
| SUITE-OBS-6 | A deployment has one audit trail, chained by hash, with one export and one verification operation. | Audit test |
| SUITE-OBS-7 | Content is absent from telemetry by default in every component. | Log and trace inspection |

### 9.3 Reliability

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-REL-1 | In the Standard and Scale profiles, any one instance can be stopped without losing committed work. | Chaos test |
| SUITE-REL-2 | Durable work runs at least once, with effects that are safe to repeat. The components describe this in the same words. | Chaos test, document review |
| SUITE-REL-3 | Availability of 99.9% a month in the Scale profile, not counting provider outages (taken from Prism-RAG). | Operations objective |
| SUITE-REL-4 | A host stops accepting work and finishes or checkpoints what is in flight within 30 seconds (taken from Prism-RAG). | Shutdown test |
| SUITE-REL-5 | The loss of one dependency degrades only the features that need it. Without sandbox executors, code tools are unavailable. Without the knowledge interface, an agent follows its configured policy. When a provider fails, Prism Gateway falls back over the route, and refuses with a code that says whether a retry can succeed. | Fault injection |
| SUITE-REL-6 | A model call is retried at one level only, in Prism Gateway. No other component retries a model call, and a durable run does not retry a refusal that cannot succeed, such as a spent quota. | Fault injection |

### 9.4 Security and tenancy

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-SEC-1 | A tenant is isolated in the application and in the database, by row-level security, on every tenant-owned table of every component. | One isolation suite, run against every schema |
| SUITE-SEC-2 | The tenant is bound to the authenticated principal. A tenant named in a header is accepted only when the principal belongs to it, and an unchecked header is refused outside development. | Security test |
| SUITE-SEC-3 | The outbound guards of the components refuse the same destinations. | Shared test vectors |
| SUITE-SEC-4 | Document content, model output and tool results are treated as data in every component, never as instructions. | Security review |
| SUITE-SEC-5 | Secrets come from one secret provider and never appear in logs, traces, checkpoints, events or usage records. A tenant's provider credential is never placed in a model's context. | Inspection test |
| SUITE-SEC-6 | The SOC 2 control mapping is kept at suite level, so that an operator has one document to give an auditor. | Review |
| SUITE-SEC-7 | Every mandatory dependency has a permissive licence. Releases are signed and ship with a bill of materials. | Build gate |

### 9.5 Performance

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-PERF-1 | Running an assistant turn through Prism-Agents, Prism AI Workflow and Prism Gateway adds at most 100 ms at the 95th percentile to Prism-RAG's own overhead before the first model token. | Load test with a simulated model |
| SUITE-PERF-2 | An interactive run starts on the instance that accepted it, without waiting for a dispatcher poll. | Latency test |
| SUITE-PERF-3 | A streamed model token reaches the user without being buffered by any layer. Usage is recorded behind the call, never before it returns. | Streaming test |

### 9.6 Compatibility and evolution

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-CMP-1 | A suite release names one .NET version and one MAF version, and every component builds and passes against them. | A shared probe project |
| SUITE-CMP-2 | The loose seams (S2, S5, S7) tolerate a difference of one minor version between the components. The tight seams (S1, S3, S4, S6, S8, S9, S10) need the same suite release. | Compatibility matrix |
| SUITE-CMP-3 | Persisted state can be read across minor versions, so that a rolling upgrade is possible. | Upgrade test |
| SUITE-CMP-4 | A public interface that is deprecated keeps working for at least 12 months (taken from Prism-RAG). | Policy review |

## 10. Principles

1. **One owner for every concern.** Two components never build the same thing.
2. **Dependencies point down.** Prism-RAG uses Prism-Agents, Prism-Agents uses Prism AI Workflow, and all three reach models through Prism Gateway. Prism Gateway uses none of them. Nothing points up.
3. **The frameworks are used, not rebuilt.** Anything shaped like an agent loop or a graph of steps is MAF's. A model is a `Microsoft.Extensions.AI` client, whichever component asks for it.
4. **Loose by default, tight by choice.** Components meet over HTTP unless one record of a run, or one ledger, is worth sharing a process.
5. **PostgreSQL is the only mandatory dependency.** Everything else adds capacity.
6. **Each product is complete on its own.** The suite adds conventions, deployment assets and one shared component beneath the products, Prism Gateway. It adds no installer and no platform of its own.
7. **Conventions are tested.** What the suite contract says, a conformance kit checks.
8. **One way to do each thing.** One error model, one configuration mechanism, one health contract, one audit shape, one path to a model.
9. **Untrusted by default.** Content, model output and tool results are data.

## 11. Today and the target

| Concern | Today, 2026-12-24 | Target | Closed by |
|---|---|---|---|
| Durable run hosts | Two: Prism AI Workflow, and a built-in host in Prism-RAG | One: Prism AI Workflow | Prism-RAG makes Prism AI Workflow its default host (RG-5) and hands its stores over (RG-15) |
| Agent runtimes | Two: Prism-RAG's, and Prism-Agents, built and in review | One: Prism-Agents | Prism-RAG adopts Prism-Agents after its release 1.0 (RG-3) |
| Model gateways | Two: Prism Gateway, used by Prism-Agents and Prism AI Workflow; and Prism-RAG's own. Prism AI Workflow's price table and drift monitoring are obsolete | One: Prism Gateway | Prism-RAG obtains its models from the gateway (RG-10) and reads usage from its ledger (RG-11) |
| Approval stores | Two: Prism AI Workflow, and Prism-RAG | One: Prism AI Workflow | Prism-RAG's approval nodes compile to its gates (RG-6) |
| Sandboxes | Two: Prism-RAG's, and Prism-Agents' | One: Prism-Agents | Moves with the agent runtime (RG-4) |
| Audit trails | Several: Prism-RAG's global chain, Prism-Agents' chain per tenant, Prism AI Workflow's audit store, and Prism Gateway's audit sink | One trail per deployment | Prism-Agents' store, which the others write into (RG-7) |
| Outbound guards | Three | Two, held to the same vectors | The conformance kit |
| Tenant settings for row-level security | Prism-Agents proposes one pair of session settings for the suite; Prism AI Workflow uses a pair of its own | One pair | The suite contract, once agreed |
| .NET and MAF versions | Prism Gateway, Prism AI Workflow and Prism-Agents on .NET 11, the last two on MAF 1.29.0; Prism-RAG on .NET 10 and MAF 1.28 | One .NET version (.NET 11) and one MAF version per suite release | The release train; Prism-RAG moves after its release 1.0 |
| Stores for Prism AI Workflow | Closed: PostgreSQL stores and messaging over PostgreSQL ship with it (FL-1, FL-2) | PostgreSQL alone suffices | — |
| Operator screens | Three consoles (Prism AI Workflow, Prism-Agents, Prism Gateway) and Prism-RAG's web client | Open (section 12.2) | A decision |
| Suite deployment assets | Prism-RAG's assets; Prism AI Workflow's image; reference deployments of Prism-Agents and Prism Gateway | One set for three profiles | Built on Prism-RAG's assets |

## 12. Risks and decisions

### 12.1 Risks

| Risk | Why it matters | Mitigation |
|---|---|---|
| MAF moves fast | A minor release about every ten days. The components must move together, and Prism AI Workflow's adapter for MAF executors still forwards five lifecycle hooks by reflection at 1.29.0. | One release train, one shared probe in Prism-Agents that fails the build when MAF changes underneath; it runs Prism AI Workflow's cases too |
| Prism Gateway and Prism AI Workflow are dependencies of the other products | A defect or a delay in either stops the releases above it. Prism Gateway is beneath all three. | They release first on the train. Their abstractions, store contracts and conformance suites gate the others; Prism Gateway's abstractions and testing package came first so that consumers could build early |
| Prism-RAG lags behind the other three | It is on .NET 10 and MAF 1.28, with its own runtime, gateway and host, while the others have moved. The longer the gap, the larger its adoption. | Prism-RAG ships 1.0 as built, then adopts the other three on a trial branch first (RG-14); the names of the suite contract go into it before 1.0 (RG-2) |
| Edge cases of durable approvals | A request raised again by a replayed superstep gets a new identity; a resumed port approval that never finished was seen once in about 4,000 runs under load. | Recorded as open items in Prism AI Workflow; Prism-Agents has interim measures, marked in its code |
| One owner, four components | Every duplicate is paid for more than once. | The simplification plan and the change documents, in order |

### 12.2 Decisions

**Taken by the owner on 2026-12-22**

1. Prism-Agents is built by extraction from Prism-RAG's agent runtime, after Prism-RAG 1.0 has shipped as built.
2. Prism-RAG adopts Prism AI Workflow as its default host after release 1.0. The built-in host of ADR-028 is retired after one release that offers both, and a new decision record replaces ADR-028.
3. The names of the suite contract go into Prism-RAG before its release 1.0, while a change is still free: the metric and configuration prefixes, the tenant claim, and the trace context on outgoing calls.
4. The layering of section 1 is accepted in full: dependencies point down only. Decisions 1 to 3 rest on it.
5. The suite contract of section 6 stands as a whole, and a conformance kit keeps the products to it, not a shared library.
6. Prism AI Workflow moves from MIT to Apache-2.0, so that the three products share one licence. The repository has made the change, and it takes effect with release 1.0.0.

**Taken by the owner on 2026-12-22, after the six above**

7. Model access is a component of its own, Prism Gateway, beneath the three products and shared by all of them (Prism Gateway's decision G1; Prism-Agents' decision D14). It takes the fourth layer of section 1, and decision 4 applies to it.

**Taken by the owner on 2026-12-23**

8. Every component of the suite targets .NET 11.
9. PostgreSQL is the SQL backend of the suite and the default of every shipped host. A library may keep an in-memory fallback.

Decision 1 was narrowed on 2026-12-23: Prism-Agents is built against Prism-RAG's current code without waiting for its release 1.0, and each extracted part is checked again when that release is made. Prism-RAG still ships 1.0 as built, and adopts Prism-Agents after it.

**Still open**

1. **Operator screens.** Prism AI Workflow, Prism-Agents and Prism Gateway each ship a console for their own records, beside Prism-RAG's web client. The question is whether to keep one console for each component, linked from the web client, or to bring them together into one operator console.
2. **Prism Gateway's release line.** Whether Prism Gateway has a release line of its own, as a product that can be adopted alone, or ships only on the suite's train (its open question 1).

The [simplification plan](../design-changes/prism-suite-simplification-plan.md), draft 0.4, orders the work for four components, and lists the same two questions. The change documents for Prism AI Workflow and Prism-RAG each list further decisions for the owner.

## 13. Sources

- Prism AI Workflow: [README](../../products/Prism-Workflow/README.md), [wiki](../../products/Prism-Workflow/docs/wiki.md) and [changelog](../../products/Prism-Workflow/CHANGELOG.md).
- Prism-Agents: [system requirements](../Prism-Agents/product/requirements/system-requirements.md), draft 0.9, [architecture](../Prism-Agents/architecture/prism-agents-architecture.md) and [implementation status](../Prism-Agents/implementation/STATUS.md).
- Prism Gateway: [README](../../products/Prism-Gateway/README.md), [system requirements](../Prism-Gateway/product/requirements/system-requirements.md), [architecture](../Prism-Gateway/architecture/prism-gateway-architecture.md) and [implementation status](../Prism-Gateway/implementation/STATUS.md).
- Prism-RAG: [README](../../products/Prism-RAG/README.md), [architecture overview](../../products/Prism-RAG/docs/design/01-architecture-overview.md), [AI runtime](../../products/Prism-RAG/docs/design/04-ai-runtime-agent-framework.md), [decision records](../../products/Prism-RAG/docs/design/09-architecture-decision-records.md), [non-functional requirements](../../products/Prism-RAG/docs/product/03-non-functional-requirements.md) and [implementation status](../../products/Prism-RAG/docs/implementation/STATUS.md).
- The dependencies between components in section 4 are those of the project and package references in each component's source on 2026-12-24.
