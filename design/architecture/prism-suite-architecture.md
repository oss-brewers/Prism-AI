# Prism AI Suite: Strategic Product Architecture

| | |
|---|---|
| Status | Draft 0.3. The owner took six decisions on 2026-12-22, and none is open at suite level (section 12.2) |
| Date | 2026-12-22 |
| Covers | Prism AI Workflow, Prism-Agents and Prism-RAG |
| Companion | [Simplification plan](../design-changes/prism-suite-simplification-plan.md) |

## 1. Summary

The Prism AI suite is three .NET products built on Microsoft Agent Framework (MAF). They stack into three layers, and each layer has one job.

| Layer | Product | Its job |
|---|---|---|
| Knowledge and experience | Prism-RAG | Know what the organisation's content says, and give people a place to use it. |
| Agents | Prism-Agents | Decide what an agent may do, and record what it did. |
| Runs | Prism AI Workflow | Keep work alive across restarts, waits and approvals. |

Each product is useful alone. Together, a higher layer uses the layers below it through a few named seams, and dependencies point one way: Prism-RAG uses Prism-Agents, and Prism-Agents uses Prism AI Workflow.

The suite is designed for the person who operates it. A deployment has one mandatory dependency (PostgreSQL), one identity and tenant model, one durable run host, one approval queue, one audit trail and one telemetry pipeline. Section 7 states these as commitments and section 9 as requirements.

That is the target. Today the products overlap: durable run hosting exists twice, and the agent runtime is about to. Section 11 lists the gaps, and the [simplification plan](../design-changes/prism-suite-simplification-plan.md) closes them.

![Prism AI suite at a glance: Prism-RAG on top of Prism-Agents on top of Prism AI Workflow, connected by seams S1 to S7, with the suite contract crossing every seam and a shared foundation underneath](images/prism-suite-overview.svg)

*Figure 1. The suite at a glance. Who uses each layer (left), what each layer owns (centre), the seams of section 4 (arrows), the suite contract of section 6 (right), and the foundation and operating model of section 7 (bottom).*

### 1.1 The suite as a whole

The Prism AI suite gives a .NET organisation AI that it runs on its own infrastructure and can hold to account: answers that cite their sources, agents whose every action is bounded and recorded, and work that survives restarts and waits for people. It needs PostgreSQL and a model endpoint, hosted or local, and nothing else.

Before an organisation lets AI act on its behalf, it asks four questions: what did the system know, what was it allowed to do, who approved it, and can that be shown afterwards? Each product answers part of this, and the suite answers all of it. Prism-RAG says what the content says and where. Prism-Agents decides what an agent may do and records what it did. Prism AI Workflow keeps the work alive and asks a person when policy says so. Afterwards, an answer leads back to its citations, an action to its approval, and a run to its model calls and their cost (section 8.5).

Three products become a suite because they share what an operator and an auditor care about: one tenant, one run identifier and one trace across every product, one approval queue, one audit trail and one database. The person who runs it sees one system with one of each thing (section 7), not three products side by side.

### 1.2 Each product on its own

Each product is complete without the others (principle 6). A feature that needs an absent product is switched off with a clear message, and nothing else fails (SUITE-OPS-8).

| Used alone | What it offers | What the user brings | How it runs |
|---|---|---|---|
| Prism AI Workflow | Durable business processes, with or without AI: runs that survive restarts, approval gates with quorum, deadlines and segregation of duties, triggers on events between services, an event history for each run, and an operator console. Workflows are written in C# or as a JSON document. | Identity: the tenant comes from the authenticated caller | A library in the user's own service, or the reference host. Its stores are SQL Server today; in the target, PostgreSQL alone suffices |
| Prism-Agents | Governed agents in a .NET application: model access with retry, fallback and cost, tools and MCP connections under policy, a code sandbox, guardrails, limits and budgets per tenant, an audit record, and a kit to test and evaluate agents | Knowledge, the user interface and authentication | An embedded library. With its in-process host and in-memory stores it needs only a model provider. Runs are not durable, and an approval waits in memory for the application to decide |
| Prism-RAG | A knowledge platform: connectors and ingestion, retrieval that cites its sources, memory, assistants, search apps, a visual canvas, a web client, workspaces and roles, and REST, OpenAI-compatible and MCP interfaces | Documents and data sources | A self-hosted platform: API, workers, web client and command line |

Prism-RAG is never quite alone. In the target it carries Prism-Agents and Prism AI Workflow inside it as libraries, so installing Prism-RAG installs the agent and run layers too: an organisation that wants cited answers gets the whole suite in one install, and never has to assemble it.

### 1.3 Two products together

| Together | What the pair adds | Seam |
|---|---|---|
| Prism-Agents and Prism AI Workflow | Durable, governed agents inside the user's own application. Each agent run is a Prism AI Workflow instance: it survives a restart at any step, a tool call that policy holds waits in the same approval queue as the steps of business workflows, and operators see agent runs in the same console. PostgreSQL is still the only service needed besides a model provider. In the target, a step of a business workflow can itself be a governed agent | S1, tight; S6 in the target |
| Prism-Agents and Prism-RAG | Agents in the user's application that know what the organisation's content says: retrieval with citations, and memory, over Prism-RAG's API or MCP server. The application keeps its own interface | S2, loose |
| Prism AI Workflow and Prism-RAG | Business processes that ask for cited evidence before a step decides or a person approves. In the other direction, Prism-RAG runs its ingestion and compilation pipelines on Prism AI Workflow | S5, loose, works today; S4, tight, after Prism-RAG 1.0 |

### 1.4 All three together

With all three, Prism-RAG is the front door, Prism-Agents decides what each agent may do, and Prism AI Workflow keeps each run alive. Section 5 follows one request through the three. An employee asks an assistant a question. The agent retrieves passages with their sources, and the model asks for a tool call that policy says a person must approve. The run parks without holding a process, the approver decides in the same queue as every other approval, and the run resumes from its checkpoint and answers with citations. One tenant, one run identifier and one trace connect all of it.

An agent behaves the same wherever it runs: in a Prism-RAG assistant, as a step of a business workflow, or in a developer's own application. The operator runs one container with PostgreSQL in the Minimal profile, and scales out to separate roles without changing products. There is one backup, one audit trail with one export, one dashboard pack and one tested release of all three. An auditor can start from any answer, action or run and walk back to its causes.

### 1.5 Start with one, grow into the rest

The seams are named and the contract is shared, so a second product is designed to join the first without a migration: it uses the same tenant identifier, the same database with a schema of its own, and the same telemetry names.

| Starting point | First step | Next steps |
|---|---|---|
| A business process that must not lose its place | Prism AI Workflow | Prism-Agents when a step should be done by an agent; Prism-RAG when a step needs cited evidence |
| An AI feature in a .NET application | Prism-Agents, in process | Prism AI Workflow when runs must survive restarts or wait for approval; Prism-RAG when agents need the organisation's knowledge |
| Cited answers for the people of an organisation | Prism-RAG | Nothing to add: the agent and run layers come with it |

This is the target. Today Prism AI Workflow is published as Prism Flowline 1.1.1, Prism-RAG is built and waiting for its release 1.0 with an agent runtime and run host of its own, and Prism-Agents is specified but not yet written. The combinations above arrive as the [simplification plan](../design-changes/prism-suite-simplification-plan.md) is carried out (section 11).

## 2. The three products

### 2.1 At a glance

| | Prism AI Workflow | Prism-Agents | Prism-RAG |
|---|---|---|---|
| The question it answers | Did this process run, who approved each step, and what happens if a server dies halfway? | What may this agent do, with which model, tools and budget, for which tenant, and what did it do? | What does our content say, and where exactly does it say it? |
| Typical user | Developers of business processes, operators, approvers | Developers who put agents into a .NET application | Knowledge engineers, assistant builders, end users, administrators |
| Ships as | A library, a reference host and an operator console, as the NuGet packages `PrismAI.Workflow.*` | Libraries, as the NuGet packages `PrismAI.Agents.*` | A self-hosted platform: API, workers, web client, command line; its SDK and client as the NuGet packages `PrismAI.RAG.*` |
| Useful alone when | A process needs durability, approval gates or event triggers, with or without AI | An application needs governed agents, and has its own knowledge and its own UI | An organisation wants cited answers from its documents |
| Licence | Apache-2.0 from release 1.0.0 (section 12.2, decision 6); Prism Flowline's releases stay MIT | Apache-2.0 | Apache-2.0 |
| State on 2026-12-22 | Published as Prism Flowline 1.1.1; release 1.0.0 under the new name is being prepared | Requirements at draft 0.6; no code | 131 work packages: 19 done, 112 in review; release 1.0 not yet published |

### 2.2 Prism AI Workflow: the run layer

**Purpose.** Run a workflow as a durable, observable instance that survives a restart and can wait for a person or an event for as long as it takes.

**Owns**

- The life of a run: the lease, the checkpoints, resumption on any instance, retries, cancellation and graceful drain.
- Approvals: who may approve, how many must agree, by when, what happens on expiry, segregation of duties, tenant policy with floors that a tenant cannot lower, and the approval queue.
- The event history of each run, and its live stream.
- Triggers and waits on business events between services.
- The operator's view of runs: suspend, resume, cancel, rerun, inspect.
- Authoring of business workflows, in C# or as a JSON document.

**Does not own**

- What an agent may do inside a step. That is Prism-Agents.
- Knowledge. That is Prism-RAG.
- Identity. It takes the tenant from the authenticated caller.
- An interface for end users.

### 2.3 Prism-Agents: the agent layer

**Purpose.** Let a developer define an agent and trust what it does: bound in cost and steps, limited to the tools and data its tenant allows, and fully recorded.

**Owns**

- The agent definition and the controls on its loop: limits, budgets, loop detection.
- Model access: providers, retry, fallback, capability checks, usage and cost.
- Tools: registration, MCP connections, risk classes, policy, the outbound network guard.
- The code sandbox: providers, the executor and the image.
- Guardrails on input, output and tool calls.
- Tenant policy and quotas for agents.
- The audit record of what an agent did.
- The testing and evaluation toolkit for agents.

**Does not own**

- Durable execution and approval mechanics. It defines a run-host port and uses Prism AI Workflow behind it.
- Retrieval, ingestion or memory. It consumes Prism-RAG's context layer.
- Authentication. The host application authenticates, and Prism-Agents authorises.
- Any user interface.

### 2.4 Prism-RAG: the knowledge and experience layer

**Purpose.** Turn an organisation's documents and data sources into governed, searchable knowledge, and give people assistants, search and agents on top of it, with every answer citing its source.

**Owns**

- Content: connectors, ingestion, document intelligence, chunking and indexing.
- Retrieval with citations, memory, and knowledge compilation. Together these are the context layer.
- The product experience: chat assistants, search apps, the visual canvas, the web client, channels.
- Workspaces, users, roles and API keys. When the suite runs as a platform, this is its identity.
- The public interface: the REST API, the OpenAI-compatible API and the MCP server.

**Does not own, in the target**

- The agent runtime: model policy, tool governance, sandbox, guardrails. That is Prism-Agents.
- Durable run hosting and approval mechanics. That is Prism AI Workflow.

Today Prism-RAG contains both, because it was built before Prism-Agents existed. The owner has decided that Prism-Agents is extracted from it after release 1.0, and the simplification plan says how.

## 3. One owner for every concern

A concern has one owner. The other products reach it through the owner's interface and do not build their own.

| Concern | Owner | How the others use it | Today |
|---|---|---|---|
| Durable runs: leases, checkpoints, resumption | Prism AI Workflow | Prism-Agents through its run-host port; Prism-RAG through its workflow host port | Prism-RAG also has a built-in host on PostgreSQL |
| Approvals and the approval queue | Prism AI Workflow | Tool-call approvals of Prism-Agents; approval nodes of the Prism-RAG canvas | Prism-RAG also persists approval requests of its own |
| Run event history and live stream | Prism AI Workflow | Projected to the public events of each product | Prism-RAG also keeps run events |
| Events between services | Prism AI Workflow | Published and awaited by workflows | Prism-RAG has an internal outbox, which stays internal |
| Agent loop controls | Prism-Agents | Prism-RAG's assistants and agent nodes | Prism-RAG has its own |
| Model access, usage and cost | Prism-Agents | Prism-RAG resolves a workspace's model and hands it over; Prism AI Workflow's model node | Prism-RAG has a model gateway; Prism AI Workflow has a model node with pricing and drift |
| Tools, MCP client, tool policy | Prism-Agents | Prism-RAG's tool catalogue is the screen in front of it | Prism-RAG has its own |
| Code sandbox | Prism-Agents | Prism-RAG's code nodes and tools | Prism-RAG has a sandbox port, two providers and an executor host |
| Guardrails | Prism-Agents | Prism-RAG | Prism-RAG has its own |
| Outbound network guard | Prism-Agents; Prism AI Workflow keeps one for its own nodes | Prism-RAG | Three implementations |
| Audit trail | Prism-Agents holds the store; Prism AI Workflow writes into it through its audit interface | Prism-RAG writes platform events into the same trail | Three audit mechanisms; Prism-RAG's is built and hash-chained |
| Knowledge, retrieval, citations, memory | Prism-RAG | Prism-Agents over the API and MCP server; Prism AI Workflow over the API | One owner already |
| Product experience for end users | Prism-RAG | — | One owner already |
| Operator console for runs and approvals | Prism AI Workflow | Linked from the Prism-RAG web client | Two screens for two audiences; no third is needed |
| Identity, and tenant as workspace | Prism-RAG when the suite runs as a platform; otherwise the host application | Prism AI Workflow and Prism-Agents take the tenant from the authenticated principal | Three tenant mechanisms that agree on a string identifier |
| Evaluation | Prism-Agents for agent behaviour; Prism-RAG for retrieval quality | — | No overlap |
| Workflow formats | MAF's declarative format for interchange | Prism AI Workflow's JSON document and Prism-RAG's canvas stay as authoring formats | Three formats; no fourth is to be added |

## 4. Where the products meet

Seven seams connect the products. A seam is either tight (one process, one MAF version, one database) or loose (HTTP, independent versions). Loose is the default, and tight is chosen where one record of a run is worth the coupling.

| # | From and to | What crosses | Contract | Coupling | State |
|---|---|---|---|---|---|
| S1 | Prism-Agents to Prism AI Workflow | Durable runs and approvals | The run-host port, with Prism AI Workflow embedded as a library | Tight | Decided. Eight gaps in Prism AI Workflow are open (FLW-1 to FLW-8 in the Prism-Agents requirements) |
| S2 | Prism-Agents to Prism-RAG | Knowledge and memory for an agent | REST API with its .NET client; MCP server | Loose | Decided. Needs Prism-RAG's retrieval routes to be released |
| S3 | Prism-RAG to Prism-Agents | Prism-RAG's assistants and canvas agents run on the agent runtime | Library, in process | Tight | Decided: Prism-Agents is extracted from Prism-RAG's runtime after release 1.0. Today Prism-RAG runs them on its own runtime |
| S4 | Prism-RAG to Prism AI Workflow | Ingestion, compilation and other pipeline runs | Prism-RAG's workflow host port | Tight | Decided: Prism AI Workflow becomes the default host after release 1.0. Today it is designed as an optional provider (ADR-028) |
| S5 | Prism AI Workflow to Prism-RAG | A business workflow asks for cited evidence | REST API with an API key | Loose | Works today for the routes that exist |
| S6 | Prism AI Workflow to Prism-Agents | A step of a business workflow is a governed agent | An agent bound as a workflow node. The node type ships in a Prism-Agents package, so the dependency still points down | Tight | Target |
| S7 | An agent to Prism AI Workflow | An agent hands a decision to a business process | A tool that starts or signals a workflow over Prism AI Workflow's HTTP API | Loose | Target. No work is planned yet |

Three things cross every seam and are not seams themselves: the tenant, the trace and the audit record. Section 6 fixes how each is carried.

## 5. A request, end to end

An employee asks an assistant a question. The assistant needs knowledge and one tool call that policy says a person must approve.

![Sequence of a request: the employee asks Prism-RAG, Prism-Agents runs the agent on a Prism AI Workflow instance, the run parks for approval and resumes, and the answer returns with citations](images/prism-suite-request.svg)

*Figure 2. A request, end to end. The numbers are the sixteen steps referred to below.*

One tenant, one run identifier and one trace run through all sixteen steps. The approver sees the request in the same queue as the approvals of business workflows. The run survives a restart at any step after the third.

## 6. The suite contract

The products stay consistent through a short written contract, not through a shared library. Each product implements it, and a conformance kit tests it. A fourth code base would cost more to version than these conventions cost to keep.

| Topic | Convention |
|---|---|
| Tenant | One identifier. Prism-RAG's workspace id is the tenant id in Prism AI Workflow and Prism-Agents. It is bound to the authenticated principal: it comes from a `tenant_id` claim, or the caller chooses it among the workspaces the principal belongs to. A tenant header that is not checked against the principal is accepted in development only. |
| Run identifier | One identifier for a run in all three products. It is the idempotency key of the Prism AI Workflow instance. |
| Trace context | The W3C `traceparent` header travels on every HTTP and MCP call between products. It is stored with the instance when a run parks, and resumed work links back to it. |
| Telemetry names | Service namespace `prism`. Service names `prism-rag`, `prism-agents`, `prism-workflow`. Attributes `prism.tenant.id`, `prism.run.id`, `prism.session.id`. The OpenTelemetry generative AI conventions for model and tool spans. Metric names start with `prism.<product>.` |
| Audit record | One shape: tenant, actor, action, target, outcome, time in UTC, run id, trace id, and a hash that covers the previous record. Content is referred to by hash and not copied. |
| Outbound guard | The same refusal rules and the same test vectors in every product: loopback, private, link-local and cloud metadata addresses are refused unless allow-listed, and every redirect is checked. |
| Health | `/health/live` and `/health/ready` on every host. Readiness reflects required dependencies only. |
| Configuration | .NET configuration with keys under `Prism:<Product>:`. Settings are validated at start-up, and an error names the setting and the fix. |
| Errors | Problem details with a stable code over HTTP, and a flag that says whether a retry can succeed. |
| Database | One PostgreSQL database per deployment, one schema per product, row-level security on every tenant-owned table, one migration tool. |
| Time and identifiers | UTC in RFC 3339. Identifiers are time-ordered and opaque. |

## 7. Operating model: one of each

Simplicity for the operator comes from having one of each thing. Each row is a commitment that the products hold between them.

| One | What it means | Delivered by |
|---|---|---|
| Mandatory dependency | PostgreSQL, and a model endpoint. A search store, object storage, a cache and a broker add capacity and are never needed for correctness. | All three |
| Identity and tenant | One sign-in and one tenant identifier across the suite. | Prism-RAG, or the host application |
| Durable run host | Every durable run, of an agent or a pipeline, is a Prism AI Workflow instance. | Prism AI Workflow |
| Approval queue | A person approves agent tool calls and business workflow steps in one place. | Prism AI Workflow |
| Agent runtime | An agent behaves the same whether it runs in Prism-RAG, in a workflow on Prism AI Workflow or in a developer's own application. | Prism-Agents |
| Audit trail | One hash-chained trail per deployment, with one export. | Prism-Agents |
| Telemetry pipeline | One OpenTelemetry export, one set of names, one dashboard pack. | The suite contract |
| Configuration model | One mechanism, one key root, validation at start-up. | The suite contract |
| Backup | One PostgreSQL backup, with the file store, restores everything. | All three |
| Upgrade | A suite release is a tested set of three product versions on one .NET version and one MAF version. | The release train |

### 7.1 Deployment shapes

The suite ships no installer and no fourth product. It ships deployment assets for three profiles, which are the profiles Prism-RAG already defines.

| | Minimal | Standard | Scale |
|---|---|---|---|
| For | Evaluation, small teams | Most production use | Large corpora, many tenants |
| Processes | One container. Prism-RAG's API with all roles, with Prism-Agents and Prism AI Workflow in process | API instances and worker instances; sandbox executors | Each role scaled on its own on Kubernetes |
| Database | PostgreSQL | PostgreSQL, managed or highly available | PostgreSQL, highly available, with a read replica |
| Optional parts | None | Object storage, a cache, a specialised search store | The same, with a broker |
| Sandbox | Off, or a local container engine | Container provider with gVisor or Kata Containers | Remote executor pool |

![The Minimal profile: one container with Prism-RAG, Prism-Agents and Prism AI Workflow, connected to PostgreSQL with one schema per product, a model endpoint and an optional OpenTelemetry collector](images/prism-suite-minimal-profile.svg)

*Figure 3. The Minimal profile.*

A team that uses one product alone has a simpler shape still: Prism AI Workflow or Prism-Agents as a library inside its own service.

### 7.2 Everyday operations

| Task | The one way to do it |
|---|---|
| Install | Start the profile's assets. The first start applies migrations and creates the first administrator. |
| Upgrade | Move to the next suite release. One migration tool runs before the new version starts. A rolling upgrade works within a minor version. |
| Back up and restore | Back up PostgreSQL and the file store at one point in time. After a restore, parked runs resume. |
| Scale | Add instances. Any instance can resume any run, because leases live in the database. |
| Rotate a secret | Change it in the secret provider. It takes effect without a restart. |
| Offboard a tenant | One operation removes the tenant's data from all three products and leaves its audit records for their retention period. |
| Find out why a run failed | Open the run by its identifier. Its timeline, trace, approvals, model calls and cost hang off that one identifier. |

## 8. Monitoring and traceability

### 8.1 Identifiers that tie everything together

| Identifier | Names | Links |
|---|---|---|
| Tenant id | A tenant, which is a workspace | Everything below |
| Trace id | One user action | Spans in all three products, and log lines |
| Run id | One run | The Prism AI Workflow instance, the Prism-Agents run record, the Prism-RAG run and conversation turn |
| Session id | One conversation | The runs that share its history |
| Step and tool-call id | One model call, and one tool call it asked for | The model response, the tool result, the sandbox execution |
| Approval id | One request for a decision | The tool call or the workflow node, the approvers, the policy version |
| Source ids | Dataset, document, document version and chunk | A citation in an answer |
| Audit record id | One audited fact | The actor, the run and the previous record |

### 8.2 Tracing

- One trace covers a user action from the API request through retrieval, model calls, tool calls and workflow steps, in all three products.
- A run that parks for an hour or a week is still one story. The trace context is stored with the instance, and the resumed work links to the trace that started it.
- Model and tool spans follow the OpenTelemetry generative AI conventions, so any backend that understands them shows token use and latency without custom work.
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
| Model tokens, cost and errors | By tenant, agent, provider and model | Prism-Agents |
| Tool and sandbox failures | By tool, and by sandbox provider | Prism-Agents |
| Budget and quota refusals | Runs that were stopped or refused by a limit | Prism-Agents |

Dashboards and alert rules for these signals ship as files with the deployment assets: a suite overview, a view for one tenant, and a drill-down for one run.

### 8.4 A timeline that does not depend on the telemetry backend

Every run has a persisted, ordered event history in Prism AI Workflow. It is the user-visible timeline of the run and the source of lifecycle events. It works when no telemetry backend is installed, which the Minimal profile allows.

### 8.5 Audit and lineage

Traceability means that an auditor can start from any result and walk back to its causes.

![Lineage: an answer leads back to citations, chunks, a document version and the source item; an action to its tool call, approval, approvers and policy version; a run to its agent version, model calls and cost](images/prism-suite-lineage.svg)

*Figure 4. Audit and lineage. Box colours show which product holds each record.*

- **From an answer** to the passages that were supplied, the document version each came from, and the source item.
- **From an action** to the tool call, the approval that allowed it, who approved, and the policy that required approval.
- **From a run** to the agent version, every model call, and what it cost.
- **From a change of settings** to the person who made it.

One audit trail per deployment holds the facts, chained by hash so that a missing or changed record is detectable. Content is referred to by hash, so deleting a conversation leaves the trail intact.

## 9. Suite requirements

These requirements bind the suite as a whole. Each product keeps its own requirements, and nothing here lowers them. Targets marked as taken from Prism-RAG are its published ones. The other numbers are proposals.

### 9.1 Simplicity and operation

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-OPS-1 | The Minimal profile runs all three products in one application container with PostgreSQL and nothing else. | Deployment test |
| SUITE-OPS-2 | From the published assets, an operator reaches a cited answer from an agent that used one approved tool call within 30 minutes. | Timed walkthrough |
| SUITE-OPS-3 | No optional component is needed for correctness. A cache, a broker, object storage and a specialised search store only add capacity. | Deployment test without them |
| SUITE-OPS-4 | One migration tool brings the database of all three products to the version a suite release needs. A host refuses to start against a schema that it does not support. | Upgrade test |
| SUITE-OPS-5 | One backup of PostgreSQL and the file store restores the suite. Recovery point 15 minutes, recovery time 2 hours (taken from Prism-RAG). | Restore drill |
| SUITE-OPS-6 | Every setting is documented by generation and validated at start-up, under one key root. | Asset validation |
| SUITE-OPS-7 | One operation removes a tenant's data from all three products. | Offboarding test |
| SUITE-OPS-8 | Each product works alone. A suite feature that needs an absent product is switched off with a clear message, and nothing else fails. | Tests of each product alone |

### 9.2 Monitoring and traceability

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-OBS-1 | One trace spans a user action across the three products, including across a durable wait. | Trace-shape test |
| SUITE-OBS-2 | Every span, log line, run event and audit record carries the tenant id, and the run id where there is one. | Inspection test |
| SUITE-OBS-3 | Every run has a persisted timeline that needs no telemetry backend. | Functional test |
| SUITE-OBS-4 | Dashboards and alert rules for the signals of section 8.3 ship with the deployment assets. | Asset review |
| SUITE-OBS-5 | From an answer, its sources can be listed; from an action, its approval; from a run, its model calls and cost. Each is one documented query. | Lineage test |
| SUITE-OBS-6 | A deployment has one audit trail, chained by hash, with one export and one verification operation. | Audit test |
| SUITE-OBS-7 | Content is absent from telemetry by default in all three products. | Log and trace inspection |

### 9.3 Reliability

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-REL-1 | In the Standard and Scale profiles, any one instance can be stopped without losing committed work. | Chaos test |
| SUITE-REL-2 | Durable work runs at least once, with effects that are safe to repeat. The three products describe this in the same words. | Chaos test, document review |
| SUITE-REL-3 | Availability of 99.9% a month in the Scale profile, not counting provider outages (taken from Prism-RAG). | Operations objective |
| SUITE-REL-4 | A host stops accepting work and finishes or checkpoints what is in flight within 30 seconds (taken from Prism-RAG). | Shutdown test |
| SUITE-REL-5 | The loss of one dependency degrades only the features that need it. Without sandbox executors, code tools are unavailable. Without the knowledge interface, an agent follows its configured policy. | Fault injection |

### 9.4 Security and tenancy

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-SEC-1 | A tenant is isolated in the application and in the database, by row-level security, on every tenant-owned table of all three products. | One isolation suite, run against all three schemas |
| SUITE-SEC-2 | The tenant is bound to the authenticated principal. A tenant named in a header is accepted only when the principal belongs to it, and an unchecked header is refused outside development. | Security test |
| SUITE-SEC-3 | The outbound guards of the three products refuse the same destinations. | Shared test vectors |
| SUITE-SEC-4 | Document content, model output and tool results are treated as data in all three products, never as instructions. | Security review |
| SUITE-SEC-5 | Secrets come from one secret provider and never appear in logs, traces, checkpoints or events. | Inspection test |
| SUITE-SEC-6 | The SOC 2 control mapping is kept at suite level, so that an operator has one document to give an auditor. | Review |
| SUITE-SEC-7 | Every mandatory dependency has a permissive licence. Releases are signed and ship with a bill of materials. | Build gate |

### 9.5 Performance

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-PERF-1 | Running an assistant turn through Prism-Agents and Prism AI Workflow adds at most 100 ms at the 95th percentile to Prism-RAG's own overhead before the first model token. | Load test with a simulated model |
| SUITE-PERF-2 | An interactive run starts on the instance that accepted it, without waiting for a dispatcher poll. | Latency test |
| SUITE-PERF-3 | A streamed model token reaches the user without being buffered by any layer. | Streaming test |

### 9.6 Compatibility and evolution

| ID | Requirement | Verified by |
|---|---|---|
| SUITE-CMP-1 | A suite release names one .NET version and one MAF version, and all three products build and pass against them. | A shared probe project |
| SUITE-CMP-2 | The loose seams (S2, S5, S7) tolerate a difference of one minor version between the products. The tight seams (S1, S3, S4, S6) need the same suite release. | Compatibility matrix |
| SUITE-CMP-3 | Persisted state can be read across minor versions, so that a rolling upgrade is possible. | Upgrade test |
| SUITE-CMP-4 | A public interface that is deprecated keeps working for at least 12 months (taken from Prism-RAG). | Policy review |

## 10. Principles

1. **One owner for every concern.** Two products never build the same thing.
2. **Dependencies point down.** Prism-RAG uses Prism-Agents, Prism-Agents uses Prism AI Workflow, and all three use MAF. Nothing points up.
3. **The framework is used, not rebuilt.** Anything shaped like an agent loop or a graph of steps is MAF's.
4. **Loose by default, tight by choice.** Products meet over HTTP unless one record of a run is worth sharing a process.
5. **PostgreSQL is the only mandatory dependency.** Everything else adds capacity.
6. **Each product is complete on its own.** The suite adds conventions and deployment assets, not a fourth product.
7. **Conventions are tested.** What the suite contract says, a conformance kit checks.
8. **One way to do each thing.** One error model, one configuration mechanism, one health contract, one audit shape.
9. **Untrusted by default.** Content, model output and tool results are data.

## 11. Today and the target

| Concern | Today | Target | Closed by |
|---|---|---|---|
| Durable run hosts | Two: Prism AI Workflow, and a built-in host in Prism-RAG | One: Prism AI Workflow | Prism AI Workflow gains PostgreSQL stores; Prism-RAG makes Prism AI Workflow its default host |
| Agent runtimes | One built in Prism-RAG; one specified as Prism-Agents | One: Prism-Agents | Prism-Agents is built by extraction from Prism-RAG's runtime |
| Approval stores | Two: Prism AI Workflow, and Prism-RAG | One: Prism AI Workflow | Prism AI Workflow gains approvals for tool calls |
| Sandboxes | One in Prism-RAG; one specified in Prism-Agents | One: Prism-Agents | Moves with the agent runtime |
| Model gateways | Prism-RAG's, and Prism AI Workflow's model node | One policy pipeline in Prism-Agents | Moves with the agent runtime; Prism AI Workflow's node stays thin |
| Audit trails | Three mechanisms | One trail per deployment | The suite contract, and one store |
| Outbound guards | Three | Two, held to the same vectors | The conformance kit |
| MAF version | Prism AI Workflow and Prism-RAG pin 1.28; Prism-Agents needs 1.29 | One version per suite release | The release train |
| Stores for Prism AI Workflow | SQL Server, Redis, RabbitMQ | PostgreSQL alone suffices | A PostgreSQL store package and messaging adapter |
| Suite deployment assets | Prism-RAG's assets; Prism AI Workflow's image | One set for three profiles | Built on Prism-RAG's assets |

## 12. Risks and decisions

### 12.1 Risks

| Risk | Why it matters | Mitigation |
|---|---|---|
| MAF moves fast | A minor release about every ten days. Three products must move together, and Prism AI Workflow's adapter for MAF executors reflects over protected methods. | One release train, one shared probe that fails the build when MAF changes underneath |
| Prism AI Workflow becomes a dependency of both other products | A defect or a delay in Prism AI Workflow stops two releases. | Prism AI Workflow releases first on the train. Its store contracts and chaos tests gate the other two |
| Moving the agent runtime out of Prism-RAG | Prism-RAG's code is built and waiting for review. Moving it before release 1.0 would put that release at risk. | Prism-RAG ships 1.0 as built. The move follows it |
| Tool-call approvals do not fit Prism AI Workflow's gates as they are | A gate sits in front of a workflow node, and a rejection ends the run. An agent needs a gate inside its loop and a rejection that goes back to the model. | A probe before design starts; a change in Prism AI Workflow if the probe shows the need |
| One owner, three products | Every duplicate is paid for three times. | The simplification plan, in order |

### 12.2 Decisions

**Taken by the owner on 2026-12-22**

1. Prism-Agents is built by extraction from Prism-RAG's agent runtime, after Prism-RAG 1.0 has shipped as built.
2. Prism-RAG adopts Prism AI Workflow as its default host after release 1.0. The built-in host of ADR-028 is retired after one release that offers both, and a new decision record replaces ADR-028.
3. The names of the suite contract go into Prism-RAG before its release 1.0, while a change is still free: the metric and configuration prefixes, the tenant claim, and the trace context on outgoing calls.
4. The layering of section 1 is accepted in full: dependencies point down only. Decisions 1 to 3 rest on it.
5. The suite contract of section 6 stands as a whole, and a conformance kit keeps the products to it, not a shared library.
6. Prism AI Workflow moves from MIT to Apache-2.0, so that the three products share one licence. The repository has made the change, and it takes effect with release 1.0.0.

**Still open**

None at suite level. The simplification plan keeps two open questions of its own, in its section 11.

## 13. Sources

- Prism AI Workflow: [README](../../Prism-Workflow/README.md) and [wiki](../../Prism-Workflow/docs/wiki.md).
- Prism-RAG: [README](../../Prism-RAG/README.md), [architecture overview](../../Prism-RAG/docs/design/01-architecture-overview.md), [AI runtime](../../Prism-RAG/docs/design/04-ai-runtime-agent-framework.md), [decision records](../../Prism-RAG/docs/design/09-architecture-decision-records.md), [non-functional requirements](../../Prism-RAG/docs/product/03-non-functional-requirements.md) and [implementation status](../../Prism-RAG/docs/implementation/STATUS.md).
- Prism-Agents: [system requirements](../Prism-Agents/product/requirements/system-requirements.md), draft 0.6.
