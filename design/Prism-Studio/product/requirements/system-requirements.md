# Prism AI Studio System Requirements

| | |
|---|---|
| Status | Draft 0.1. A proposal to the owner. Decisions S1 and S2 are the owner's; the others are positions this document proposes (section 2). **On 2026-12-30:** the owner confirmed S3 to S10 on 2026-12-28 (section 2), and the product is built in `products/Prism-Studio`: 96 work packages, all done ([status](../../implementation/STATUS.md)). Its milestone *Release* is not reached, and nothing is released |
| Date | 2026-12-24 |
| Scope | Version 1.0 of the product |
| Companions | [Architecture](../../architecture/prism-studio-architecture.md); [design](../../design/README.md); [changes to Prism-RAG](../../../design-changes/prism-rag-changes.md), draft 0.3, which this product receives code from |

## 1. Purpose

Prism AI Studio is where a person builds a complete AI solution without writing code. On a visual canvas they design agents, teams of agents, the flows that orchestrate them, and the knowledge those agents work from. They test what they designed, publish it as an application, and operate it.

It sits above every other product of the Prism AI suite and stitches them together. Each of the others does one thing and has no experience of its own: Prism Gateway reaches models, Prism AI Workflow keeps runs alive, Prism-Agents governs what an agent may do, and Prism-RAG holds context and knowledge. Studio is the one place where a workspace is created, where its models, tools, sandboxes and context layers are set up, and where a design becomes something those four run.

A solution may have a context layer or none. An agent that only calls tools, or a flow of agents with no documents behind it, is a complete solution, and Studio builds it without Prism-RAG being installed.

Studio designs and publishes. It does not run. It has no agent loop, no run host, no path to a model and no retrieval of its own: when a design is published it becomes artefacts that the other products execute, and a published solution keeps running when the design part of Studio is stopped.

Version 1.0 is not written from nothing. Prism-RAG was built as a platform, with a web client, a canvas, assistants, agents, channels and accounts. Those parts leave Prism-RAG and become Studio (decision S3).

## 2. Decisions

| # | Decision | Status | Where it shows |
|---|---|---|---|
| S1 | The experience of the suite is a product of its own, Prism AI Studio, above the other four. It provides the canvas on which RAG, agents and multi-agent orchestration are designed, with a visual interface and no code | Taken by the owner, 2026-12-24 | Throughout |
| S2 | A solution is complete with or without a context layer. Nothing in Studio requires Prism-RAG | Taken by the owner, 2026-12-24 | STU-CTX-1, STU-PLT-4 |
| S3 | Version 1.0 is built by moving the experience out of Prism-RAG, as code with its tests, and not by writing it again; the web client is the exception, built new in React and TypeScript (the owner's decision of 2026-12-25) | Taken by the owner, 2026-12-28 | Section 7.16; design 11 |
| S4 | Studio designs, publishes and operates. The components run. Studio adds no agent loop, no durable host, no model client, no retrieval and no sandbox | Taken by the owner, 2026-12-28 | STU-PLT-1 |
| S5 | A published design is a set of immutable artefacts. The components read them through their own source interfaces, and need the design part of Studio for nothing at run time | Taken by the owner, 2026-12-28 | Section 7.9 |
| S6 | Studio owns identity when the suite runs as a platform: accounts, workspaces and roles. A workspace is the tenant of every component | Taken by the owner, 2026-12-28 | Section 7.1 |
| S7 | Studio is the one console for an operator. Each component keeps its own console for use alone | Taken by the owner, 2026-12-28; it answers the suite's open decision SU-7 | Section 7.12 |
| S8 | The canvas document is the authoring format that Prism-RAG had, moved. Studio adds no workflow format to the suite, and generates no code | Taken by the owner, 2026-12-28 | STU-CNV-2 |
| S9 | PostgreSQL is the only service Studio needs. It targets .NET 11, uses the names of the suite contract and is open source under the Apache License 2.0 | Taken by the owner, 2026-12-28, from the suite decisions of 2026-12-23 | Section 8 |
| S10 | No code: nothing a builder does in Studio requires a programming language. Where a builder chooses to write a script, it runs only in a sandbox | Taken by the owner, 2026-12-28 | STU-CNV-9, STU-FLW-7 |

## 3. Terms

| Term | Meaning |
|---|---|
| Workspace | An isolated space of one team or customer. It is the tenant of the suite contract: the same identifier in every component |
| Solution | A named set of designs in a workspace that are built, versioned and published together |
| Design | One thing a builder draws: an agent, a team, a flow or a context layer |
| Canvas | The visual surface on which a design is drawn, and the document that holds it |
| Agent | A model with instructions, tools, knowledge, memory, guardrails and limits. Its design becomes an agent definition of Prism-Agents |
| Team | Several agents and the pattern by which they work together |
| Flow | A graph of steps: agents, conditions, loops, approvals, waits. Its design becomes a workflow of Prism AI Workflow |
| Context layer | The knowledge a solution works from: datasets, their sources, the templates that ingest and extract, memories, and how they are retrieved. Its design becomes datasets and templates of Prism-RAG |
| App | A published way to use a design: a chat, a search page, an API, a channel, a schedule or a webhook |
| Catalogue | What a workspace has set up for its designs to use: models, tools, MCP servers, skills, guardrails, sandboxes, prompts, secrets |
| Sandbox | A named profile under which code runs in isolation: its isolation level, its limits and the destinations it may reach |
| Draft | The state of a design that is being edited |
| Version | A published, immutable state of a design |
| Release | A set of versions of a solution's designs that were published together |
| Artefact | What a version compiles to, in the form the component that runs it understands |
| Component | One of the four products beneath Studio: Prism Gateway, Prism AI Workflow, Prism-Agents, Prism-RAG |
| Plane | Studio's interface to one component |

## 4. Users

| User | What they need from Studio |
|---|---|
| Builder | Draw an agent, a team, a flow or a context layer, try it, and publish it, without writing code |
| Knowledge engineer | Connect sources, choose how documents are ingested and what is extracted, and see whether retrieval finds the right passages |
| Workspace administrator | Set up models, tools, sandboxes and secrets, invite people, cap spend, decide what builders may use |
| End user | Use a published app: ask, get an answer with its sources, approve or answer when asked |
| Approver | See what waits for a decision, with what was asked and why, and decide |
| Operator | Install and upgrade, see what runs, find out why something failed, offboard a workspace |
| Application developer | Call a published app from code, and take a solution out of Studio as a package |
| Security reviewer | See who may do what, what leaves the deployment, and what was recorded |

## 5. Conventions

Each requirement has an identifier and a priority:

- **Must**: required for version 1.0.
- **Should**: expected in 1.0, and may slip to a later 1.x release with a recorded reason.
- **Could**: wanted, and not planned for 1.0.

Identifiers are stable. A requirement keeps its identifier when its wording changes, and the identifier of a removed requirement is not reused. Every identifier starts with `STU-`.

*From Prism-RAG* names the requirement areas of [Prism-RAG's functional requirements](../../../../products/Prism-RAG/docs/product/02-functional-requirements.md) that a section takes over. Those requirements are met by code that exists, and move here with it.

## 6. What Studio builds on

| Component | What Studio uses it for | Without it |
|---|---|---|
| Prism Gateway | Every model a design names. A workspace's connections, routes, defaults and quotas. Usage and cost | Studio does not start: every solution calls a model |
| Prism-Agents | Running an agent. Tools, MCP connections, guardrails, the sandbox, approvals of tool calls, the audit trail | Studio does not start |
| Prism AI Workflow | Running a flow or a team. Durable runs, approval gates, the approval queue, the event history | Studio does not start |
| Prism-RAG | A context layer: datasets, sources, templates, retrieval, memory, cited answers | Context layers are switched off, with a message that says why. Everything else works |

Studio depends on all four and none depends on Studio. Section 7.17 lists what Studio needs of each that it does not yet have.

## 7. Functional requirements

### 7.1 Workspaces and identity

*From Prism-RAG: FR-ID.*

| ID | Requirement | Priority |
|---|---|---|
| STU-WSP-1 | A person signs in with a local account or through an OpenID Connect provider. Local accounts support passkeys and a second factor | Must |
| STU-WSP-2 | A workspace is created in one step. Creating it prepares the tenant in every installed component: model settings in Prism Gateway, tenant settings in Prism-Agents, and limits in Prism-RAG when it is present | Must |
| STU-WSP-3 | A workspace has members with one of four roles: owner, administrator, builder, viewer. People are invited by email or provisioned through SCIM | Must |
| STU-WSP-4 | The workspace identifier is the tenant identifier of the suite contract, bound to the authenticated person. No component is ever called for a workspace the caller does not belong to | Must |
| STU-WSP-5 | A design, a catalogue item and an app are private to their owner or shared with the workspace, and can be granted to a person or a group with a role | Must |
| STU-WSP-6 | A workspace has API keys with a scope, for calling its published apps and Studio's own API. A key is shown once and stored as a hash | Must |
| STU-WSP-7 | Removing a workspace removes its data from Studio and from every component in one operation, and reports what each removed. Audit records stay for their retention period | Must |
| STU-WSP-8 | A workspace can be exported as a package and imported into another deployment | Should |
| STU-WSP-9 | A deployment can run with one workspace and no sign-in, for evaluation on one machine | Should |
| STU-WSP-10 | Groups from the identity provider map to workspace roles | Should |

### 7.2 Solutions and versions

| ID | Requirement | Priority |
|---|---|---|
| STU-SOL-1 | A solution holds any number of agents, teams, flows and context layers, and the apps that publish them | Must |
| STU-SOL-2 | A solution is created empty or from a template of the gallery. The gallery ships at least: an agent with tools and no knowledge; a team under a supervisor; a question-answering assistant over documents; a GraphRAG research assistant; a corrective RAG assistant; a document-extraction context layer | Must |
| STU-SOL-3 | A design has one draft and any number of published versions. A version is immutable and numbered | Must |
| STU-SOL-4 | A draft is saved as it is edited. Two people who edit the same draft cannot silently overwrite one another: the later save is refused and shown the difference | Must |
| STU-SOL-5 | A version can be compared with another and with the draft, restored as the draft, and annotated with notes | Must |
| STU-SOL-6 | A design can refer to another design of its solution, by name. Publication pins each reference to a version | Must |
| STU-SOL-7 | A solution is exported as one package that holds its designs and the catalogue items they use, without secrets, and imported into another workspace or deployment | Must |
| STU-SOL-8 | A release publishes several designs of a solution together, or none of them | Should |
| STU-SOL-9 | A builder sees who else has a draft open | Could |

### 7.3 The canvas

*From Prism-RAG: FR-AGT-001 to FR-AGT-007; FR-ING-030.*

| ID | Requirement | Priority |
|---|---|---|
| STU-CNV-1 | One canvas editor serves the four kinds of design. A builder drags nodes from a palette, connects them, and sets each in a panel generated from the node's schema | Must |
| STU-CNV-2 | A canvas is stored as one JSON document with a schema version. A document written by an earlier version of Studio still opens | Must |
| STU-CNV-3 | The palette is not built into the client. It comes from catalogues: Studio's node pack, and what each installed component says it offers. A node of a component that is not installed is absent | Must |
| STU-CNV-4 | A checklist beside the canvas names every problem of the draft, with the node it is on and how to fix it. A draft with an error cannot be published | Must |
| STU-CNV-5 | A value of a node can refer to the output of an earlier node, to a variable of the conversation, or to a setting of the solution, chosen from a picker that offers only what is in scope and of the right type | Must |
| STU-CNV-6 | Undo and redo, copy and paste within and between canvases, automatic layout, zoom, a minimap and search work on a canvas of 500 nodes | Must |
| STU-CNV-7 | Everything the canvas does with a pointer can be done with the keyboard, and is announced to a screen reader | Must |
| STU-CNV-8 | A node shows what it will cost and how long it may take where that can be estimated: a model's price for a typical call, a limit, a timeout | Should |
| STU-CNV-9 | Conditions and mappings use one way to refer to values and a closed list of operators and functions, through a builder that needs no syntax to be typed | Must |
| STU-CNV-10 | A group of nodes can be saved as a reusable block of the workspace | Could |

### 7.4 Agents

*From Prism-RAG: FR-AGT-011 (the agent node); FR-CHAT (assistants).*

| ID | Requirement | Priority |
|---|---|---|
| STU-AGT-1 | An agent is designed on a canvas: its instructions, its model, and around it the tools, knowledge, memory, skills, guardrails and sandbox it is given | Must |
| STU-AGT-2 | The model is chosen as a route or a default of the workspace, with fallback models. Parameters are a preset or set by hand | Must |
| STU-AGT-3 | Limits are set for an agent: steps, tokens, cost, active time. They cannot exceed the workspace's ceiling, and the canvas shows the ceiling | Must |
| STU-AGT-4 | A tool is attached from the catalogue. The canvas shows its risk class, and whether a call needs a person's approval under the workspace's policy | Must |
| STU-AGT-5 | Knowledge is attached by choosing a context layer and a retrieval template of it. Without a context layer in the solution, the option is absent | Must |
| STU-AGT-6 | Memory is attached by choosing a memory of a context layer, and what the agent may read and write | Should |
| STU-AGT-7 | The agent's answer can be given a form: free text, or a structure defined by fields | Must |
| STU-AGT-8 | Instructions are written with variables, and can be drafted or improved by a model on request. A prompt of the catalogue can be reused | Should |
| STU-AGT-9 | Guardrails are attached from the catalogue for input, output and tool calls, each with what it does on a finding: block, change, or ask a person | Must |
| STU-AGT-10 | A published agent's version is recorded with each of its runs, and an old run can be opened with the design it ran | Must |

### 7.5 Teams and multi-agent orchestration

*From Prism-RAG: FR-AGT-055.*

| ID | Requirement | Priority |
|---|---|---|
| STU-ORC-1 | A team is designed on a canvas whose nodes are agents of the solution and whose connections are the pattern | Must |
| STU-ORC-2 | Supervisor pattern: one agent delegates to others as it sees fit. Each delegate runs as a child, under the parent's remaining budget | Must |
| STU-ORC-3 | Handoff pattern: an agent passes the conversation to another, which continues it. The builder draws who may hand off to whom, and what history travels | Must |
| STU-ORC-4 | Sequential pattern: agents work one after another, each on the result of the one before | Must |
| STU-ORC-5 | Concurrent pattern: agents work at the same time on the same task, and their results are combined by a rule or by an agent | Must |
| STU-ORC-6 | Group conversation: agents take turns under a manager that chooses the next speaker, up to a limit of turns | Should |
| STU-ORC-7 | A planning manager that makes and revises a plan for a group of agents | Could |
| STU-ORC-8 | A team has limits of its own: agents, depth, tokens, cost and time for the whole tree of runs | Must |
| STU-ORC-9 | A team can be a step of a flow, and a member of another team | Must |
| STU-ORC-10 | A run of a team shows which agent did what, in order, with what each cost | Must |

### 7.6 Flows

*From Prism-RAG: FR-AGT-010 to FR-AGT-030 (the node catalogue); FR-AGT-043 to FR-AGT-049 and FR-AGT-056 (execution).*

| ID | Requirement | Priority |
|---|---|---|
| STU-FLW-1 | A flow is a graph of steps with a start, drawn on the canvas. Steps are agents, teams, model calls, conditions, loops over a list, parallel branches, waits, human approvals, questions to a person, data operations, HTTP calls, tool calls and code | Must |
| STU-FLW-2 | A flow run is durable: it survives a restart at any step, and waits for a person or an event for as long as it takes without holding a process | Must |
| STU-FLW-3 | An approval step sets who may approve, how many must agree, by when, and what happens on expiry and on rejection | Must |
| STU-FLW-4 | A flow starts from an app: a message, an API call, a schedule, a webhook or an event | Must |
| STU-FLW-5 | A step that fails follows the policy the builder set for it: retry, a default value, another branch, or failure of the run | Must |
| STU-FLW-6 | A flow has limits: steps, time, cost. Reaching one ends the run with a reason | Must |
| STU-FLW-7 | A code step runs in a sandbox of the workspace and nowhere else. Without a sandbox, the step cannot be published | Must |
| STU-FLW-8 | Retrieval, a cited answer, and reading and writing memory are steps of a flow when the solution has a context layer | Must |
| STU-FLW-9 | A flow that uses only what Prism AI Workflow's document format expresses can be exported as such a document | Should |
| STU-FLW-10 | A flow can call another flow of the solution as a step | Should |

### 7.7 Context layers

*From Prism-RAG: the screens of FR-DS, FR-FILE, FR-ING, FR-CHK, FR-KC, FR-RET, FR-MEM and FR-CON. The behaviour stays in Prism-RAG.*

| ID | Requirement | Priority |
|---|---|---|
| STU-CTX-1 | A solution has zero or more context layers. With none, and with Prism-RAG not installed, every other feature of Studio works | Must |
| STU-CTX-2 | A context layer is created by connecting Studio to Prism-RAG: in the same process, or at an address with a credential | Must |
| STU-CTX-3 | A context layer's ingestion is designed visually: the sources, then for each kind of document the stages of its template (parse, chunk, enrich, extract, compile, embed, index) with their settings. What is drawn is an ingestion template of Prism-RAG, and nothing more than a template can express can be drawn | Must |
| STU-CTX-4 | An extraction is designed by naming the fields to extract, their types, the skill that guides the model, and the functions that clean and check the result. What is designed is an extraction template of Prism-RAG | Must |
| STU-CTX-5 | A template is tried on a sample document before it is published. Each stage's result is shown: the parsed blocks, the chunks, what was extracted | Must |
| STU-CTX-6 | Retrieval is designed by choosing a strategy (hybrid, graph, corrective, agentic or SQL) and its settings, as a retrieval template. A question can be tried against it, with the trace of what each step did | Must |
| STU-CTX-7 | Two retrieval templates are compared on one question, and on an evaluation set | Should |
| STU-CTX-8 | Datasets, files, documents, chunks, sources, synchronisation, compiled artifacts, the graph and memories are browsed and managed in Studio, through Prism-RAG's API | Must |
| STU-CTX-9 | A document is opened at the passage a citation points to | Must |
| STU-CTX-10 | The palette of stages, parsers, chunkers, enrichers, compilers, functions and strategies comes from Prism-RAG's catalogue. A plugin added to Prism-RAG appears without a change to Studio | Must |
| STU-CTX-11 | A solution can attach context layers of more than one Prism-RAG deployment | Could |

### 7.8 The catalogue: models, tools, skills, guardrails, sandboxes

*From Prism-RAG: FR-MOD; FR-TOOL.*

| ID | Requirement | Priority |
|---|---|---|
| STU-CAT-1 | A workspace administrator adds model connections with the workspace's own credentials, tests them, chooses default models and defines routes with fallbacks. These are Prism Gateway's tenant settings, edited through its interface | Must |
| STU-CAT-2 | A playground sends a prompt to one model or to several side by side, and shows each answer with its tokens, cost and time | Must |
| STU-CAT-3 | Tools are listed with their descriptions, parameters and risk classes. A tool that needs a credential is given one from the workspace's secrets, and the credential can be tested | Must |
| STU-CAT-4 | An MCP server is registered for a workspace with its address and credential. Its tools are listed, each can be allowed or withheld, and a change to the server's tool list is shown before it takes effect | Must |
| STU-CAT-5 | A tool is defined without code from an OpenAPI description or from one HTTP request with parameters | Should |
| STU-CAT-6 | Skills are authored, imported as folders, versioned and attached to agents and to extraction templates | Must |
| STU-CAT-7 | Guardrails are listed with their settings. A workspace administrator sets the ones every agent of the workspace must have | Must |
| STU-CAT-8 | A sandbox is created as a named profile: isolation level, CPU, memory and time limits, the destinations it may reach, how long its files are kept. Code can be run in it from Studio to try it | Must |
| STU-CAT-9 | A secret is entered once, kept in the deployment's secret store, and never shown again. Designs refer to it by name | Must |
| STU-CAT-10 | A workspace administrator decides which models, tools, MCP servers and sandboxes builders may use. A design that uses something else cannot be published | Must |
| STU-CAT-11 | Prompts are kept in the catalogue with versions and variables | Should |
| STU-CAT-12 | A deployment's operator sets what workspaces may use at most. A workspace can narrow it and never widen it | Must |

### 7.9 Testing and evaluation

*From Prism-RAG: FR-AGT-040 to FR-AGT-042 and FR-AGT-050 (test runs and run history); FR-RET-020 to FR-RET-022 (the screens).*

| ID | Requirement | Priority |
|---|---|---|
| STU-TST-1 | A draft is run from the canvas without being published. The run uses the same components as a published run, and is marked as a test in every record | Must |
| STU-TST-2 | While a run proceeds, the canvas shows where it is. Each node can be opened to see what it received, what it produced, how long it took and what it cost | Must |
| STU-TST-3 | A model's reasoning, each tool call with its arguments and result, each retrieved passage and each guardrail verdict of a run can be inspected | Must |
| STU-TST-4 | One node can be run alone, with input given by hand or taken from an earlier run | Should |
| STU-TST-5 | An evaluation set holds cases with what is expected: an outcome, tools that must or must not be called, sources that must be cited, a limit on cost. A set is run against a version, and two versions are compared case by case | Must |
| STU-TST-6 | A dry run executes a design with tools that have an effect replaced by their recorded or declared results | Should |
| STU-TST-7 | A version cannot become the live version of an app while an evaluation set that the app names fails | Should |

### 7.10 Publishing and apps

*From Prism-RAG: FR-CHAT; FR-SRCH; FR-CH; FR-AGT-051 to FR-AGT-054 (webhooks, schedules, publishing, file inputs); FR-API-010, FR-API-011 and FR-API-021.*

| ID | Requirement | Priority |
|---|---|---|
| STU-PUB-1 | Publishing a design validates it, checks it against the workspace's policy, pins its references, and stores its artefacts in one transaction. A failure leaves nothing published | Must |
| STU-PUB-2 | An app names a design and the version that is live. Changing the live version takes effect for the next run and does not disturb runs in progress, which finish on the version they started with | Must |
| STU-PUB-3 | The live version is rolled back to an earlier one in one step | Must |
| STU-PUB-4 | Chat app: a page where a user talks to an agent, a team or a flow, with streaming, citations that open the source, attachments, feedback, and questions and approvals raised by the run | Must |
| STU-PUB-5 | The chat app can be embedded in another site, with a token bound to that one app | Must |
| STU-PUB-6 | API app: a run is started, streamed, answered and cancelled over HTTP with a key, and over an interface in OpenAI's form whose model name is the app | Must |
| STU-PUB-7 | Schedule app: a flow or an agent runs at times given by a schedule | Must |
| STU-PUB-8 | Webhook app: an HTTP call from another system starts a run, checked by a signature | Must |
| STU-PUB-9 | Channel app: an agent answers in a messaging platform. Version 1.0 has Slack, Microsoft Teams, Telegram, Discord and WhatsApp | Should |
| STU-PUB-10 | Search app: a search page over a context layer with a generated summary and its citations | Should |
| STU-PUB-11 | An agent is published over the Agent-to-Agent and AG-UI protocols, through the adapters of Prism-Agents | Could |
| STU-PUB-12 | An app says who may use it: anyone with the link, signed-in members, or named people and groups | Must |
| STU-PUB-13 | A published solution keeps serving its apps while the design part of Studio is stopped | Must |

### 7.11 Runs and approvals

| ID | Requirement | Priority |
|---|---|---|
| STU-RUN-1 | Every run of a workspace is listed with its app, its design and version, who started it, its state, its duration and its cost, and can be filtered by each | Must |
| STU-RUN-2 | A run is opened on the canvas of the version it ran, with the path it took, and with its timeline of events | Must |
| STU-RUN-3 | A run can be cancelled, suspended, resumed and run again by a person with the permission | Must |
| STU-RUN-4 | One inbox lists everything that waits for a person: approvals of tool calls, approval steps of flows, and questions. Each shows what is asked, by which run, under which policy, and what happens when it expires | Must |
| STU-RUN-5 | A person is told when something waits for them, in Studio and by email | Should |
| STU-RUN-6 | From a run, its model calls are listed with what each cost, and from an answer its sources | Must |

### 7.12 Operating a deployment

*From Prism-RAG: FR-ADM.*

| ID | Requirement | Priority |
|---|---|---|
| STU-OPS-1 | Usage and cost are shown by day, model, app, design and user for a workspace, and across workspaces for an operator. An unknown cost is shown as unknown | Must |
| STU-OPS-2 | A workspace administrator sets quotas for tokens and cost. An operator sets them for a workspace | Must |
| STU-OPS-3 | The audit trail is searched, exported and verified from Studio. Studio's own actions are in the same trail: sign-in, a change of role, a publication, a change of policy | Must |
| STU-OPS-4 | One page says whether each installed component is reachable and healthy, and at which version | Must |
| STU-OPS-5 | An operator sees every workspace with its members, its usage and its state, and can suspend one | Must |
| STU-OPS-6 | A workspace sets how long conversations, runs and uploads are kept | Should |
| STU-OPS-7 | A user's data is exported or deleted on request across Studio and every component | Must |

### 7.13 Governance

| ID | Requirement | Priority |
|---|---|---|
| STU-GOV-1 | What a design may use is decided in three levels, each of which can only narrow the one above: the deployment, the workspace, the design | Must |
| STU-GOV-2 | A publication that would break the workspace's policy is refused at publication with the rule it breaks, and not discovered at run time | Must |
| STU-GOV-3 | A workspace can require that a second person approves a publication before it becomes live | Should |
| STU-GOV-4 | Every publication, change of the live version and change of policy records who made it and what changed | Must |
| STU-GOV-5 | Content from documents, models and tools is shown as data. It is never run as markup or script in the client, and never used as an instruction by Studio | Must |

### 7.14 Interfaces

*From Prism-RAG: FR-API (the experience parts).*

| ID | Requirement | Priority |
|---|---|---|
| STU-API-1 | Everything the web client does, it does through a documented HTTP API with a versioned OpenAPI description. The client has no private interface | Must |
| STU-API-2 | A command-line tool exports, imports, validates and publishes solutions, for use in a delivery pipeline | Should |
| STU-API-3 | Errors are problem details with a stable code and a flag that says whether a retry can succeed | Must |
| STU-API-4 | Events of a run reach a client as a server-sent stream that can be resumed after a disconnection | Must |
| STU-API-5 | Studio announces what changed to other systems through outbound webhooks: a publication, a run that failed, an approval that waits | Should |

### 7.15 Extensibility

| ID | Requirement | Priority |
|---|---|---|
| STU-EXT-1 | A node type is added as a package, with its schema, its executor and its tests, and appears in the palette | Must |
| STU-EXT-2 | A channel, a tool provider and a guardrail are added as packages | Should |
| STU-EXT-3 | A solution template is added to the gallery as a package or a file | Should |
| STU-EXT-4 | An extension package passes a published conformance kit | Should |

### 7.16 Origin

| ID | Requirement | Priority |
|---|---|---|
| STU-ORG-1 | Version 1.0 starts from the code that leaves Prism-RAG: its web client, canvas, node pack, and the modules Agents, Conversations, Channels and Identity, moved with their tests and history | Must |
| STU-ORG-2 | A behaviour of the moved code that changes is recorded with its reason. A behaviour that needs a component to change is recorded as a condition of section 7.17 | Must |
| STU-ORG-3 | The moved code runs agents on Prism-Agents, flows on Prism AI Workflow and models through Prism Gateway. None of Prism-RAG's own runtime comes with it | Must |

### 7.17 What Studio needs of the components

Each condition is a gap found by reading the component's code on 2026-12-24. Studio has an interim measure for each, so that none blocks version 1.0.

| ID | Component | Condition | Interim measure in Studio |
|---|---|---|---|
| STU-DEP-1 | Prism AI Workflow | A timer service ships, so that a delay and a schedule are durable | Studio's own leased scheduler |
| STU-DEP-2 | Prism AI Workflow | A definition supplied by a source may declare triggers, and is listed | Studio keeps triggers and starts instances itself |
| STU-DEP-3 | Prism AI Workflow | The routes that describe the document format take the host's authorisation | Studio maps them behind its own |
| STU-DEP-4 | Prism AI Workflow | Iteration over a list and a workflow as a step, in the document format | Studio builds definitions through the compiled interface, which has both |
| STU-DEP-5 | Prism-Agents | The record of agent versions is keyed by tenant | A version is a hash of the workspace and the content, which cannot meet another workspace's |
| STU-DEP-6 | Prism-Agents | A delegate or a handoff target that a source supplies resolves its risk and description, and its binding can name the target's version | Studio sets risk and description on the binding, and stores the target again under a name that holds its version |
| STU-DEP-7 | Prism-Agents | A library of guardrails with identifiers and settings as data | A small pack in Studio's runtime, behind Prism-Agents' guardrail interfaces |
| STU-DEP-8 | Prism-Agents | Skills as part of an agent definition | Studio attaches the framework's skills provider as a context provider |
| STU-DEP-9 | Prism-Agents | Group conversation as a tested orchestration | STU-ORC-6 is a Should |
| STU-DEP-10 | Prism-Agents | An agent as a node of a workflow document | As STU-DEP-4 |
| STU-DEP-11 | Prism Gateway | The reference host reads the tenant from `tenant_id`, as the suite contract says | Studio's host supplies its own resolver |
| STU-DEP-12 | Prism Gateway | Prices and catalogue corrections can be changed by an operator at run time | Shown read-only, from configuration |
| STU-DEP-13 | Prism-RAG | Templates, the skill library, the function catalogue, strategies, answers, the access model and the catalogue routes of its [change document](../../../design-changes/prism-rag-changes.md) | Context layers arrive with Prism-RAG's phases K4 to K6 |

## 8. Platform requirements

| ID | Requirement | Priority |
|---|---|---|
| STU-PLT-1 | Studio contains no agent loop, no durable run host, no model client, no retrieval and no sandbox. An architecture test holds it | Must |
| STU-PLT-2 | Studio needs PostgreSQL and nothing else. Its tables are in the schema `prism_studio`, with row-level security on every table a workspace owns | Must |
| STU-PLT-3 | The Minimal profile runs Studio and every component in one application container | Must |
| STU-PLT-4 | Studio starts and works with Prism-RAG absent. A test runs the whole suite of Studio without it | Must |
| STU-PLT-5 | The design part and the run-time part of Studio can run as separate processes, and scale apart | Must |
| STU-PLT-6 | Studio targets .NET 11, and the one Agent Framework version of the suite's release | Must |
| STU-PLT-7 | Names follow the suite contract: packages `PrismAI.Studio.*`, configuration under `Prism:Studio:`, service name `prism-studio`, metrics under `prism.studio.` | Must |
| STU-PLT-8 | Studio is open source under the Apache License 2.0. Every mandatory dependency has a permissive licence | Must |
| STU-PLT-9 | A component is reached in the same process or over HTTP, chosen by configuration, with the same behaviour | Should |

## 9. Quality requirements

### 9.1 Performance

| ID | Requirement | Verified by |
|---|---|---|
| STU-PERF-1 | Opening a canvas of 200 nodes takes at most 1.5 s to interactive on a mid-range laptop; a drag stays at 50 frames a second or more at 500 nodes | Client benchmark |
| STU-PERF-2 | Validating a draft of 200 nodes takes at most 300 ms at the 95th percentile | Load test |
| STU-PERF-3 | Publishing a design takes at most 5 s at the 95th percentile, without the time a context layer takes to store its templates | Load test |
| STU-PERF-4 | An app adds at most 50 ms at the 95th percentile before the first token to what the components take | Load test with a simulated model |
| STU-PERF-5 | A streamed token reaches the user without being buffered by Studio | Streaming test |
| STU-PERF-6 | Resolving a published artefact at run time needs no call to the design part, and at most one database read for each version in a process's lifetime | Inspection test |

### 9.2 Reliability

| ID | Requirement | Verified by |
|---|---|---|
| STU-REL-1 | A draft is never lost: a save that the server acknowledged survives a restart, and one it did not is kept by the client and offered again | Chaos test |
| STU-REL-2 | A publication is all or nothing | Fault injection |
| STU-REL-3 | Stopping the design part stops no run and no app | Deployment test |
| STU-REL-4 | The loss of Prism-RAG degrades only what needs it: an agent with knowledge follows the policy its design sets, and everything without knowledge is unaffected | Fault injection |
| STU-REL-5 | Any one instance can be stopped without losing committed work | Chaos test |

### 9.3 Security

| ID | Requirement | Verified by |
|---|---|---|
| STU-SEC-1 | A workspace is isolated in the application and in the database, on every table it owns | The suite's isolation suite, run against `prism_studio` |
| STU-SEC-2 | Every call to a component carries the workspace as the tenant and the person as the principal. A call is never made with more than the person may do | Security test |
| STU-SEC-3 | A secret never reaches the client, a canvas document, an exported package, a log, a trace or a model's context | Inspection test |
| STU-SEC-4 | An embed token opens one app and nothing else | Security test |
| STU-SEC-5 | A webhook is accepted only with a valid signature, and a replayed call is refused | Security test |
| STU-SEC-6 | The client renders model output, document content and tool results as inert text or sanitised markup | Client security test |
| STU-SEC-7 | Sign-in resists guessing: attempts are limited, and a second factor can be required by a workspace | Security test |

### 9.4 Usability and accessibility

| ID | Requirement | Verified by |
|---|---|---|
| STU-UX-1 | From an empty workspace with a model connection, a builder publishes a chat app over an agent with one tool in at most 10 minutes, without documentation | Timed study |
| STU-UX-2 | From an empty workspace with a model connection and Prism-RAG, a builder publishes a question-answering assistant over uploaded documents in at most 15 minutes | Timed study |
| STU-UX-3 | The client meets WCAG 2.2, level AA | Automated and manual audit |
| STU-UX-4 | Every text of the client is translatable. Version 1.0 ships the languages the moved client has | Completeness test |
| STU-UX-5 | Every error tells the person what happened and what to do next | Review |

### 9.5 Observability

| ID | Requirement | Verified by |
|---|---|---|
| STU-OBS-1 | One trace spans a user's action from the app through every component, including across a wait | Trace-shape test |
| STU-OBS-2 | Every span, log line and audit record of Studio carries the workspace as the tenant, and the run where there is one | Inspection test |
| STU-OBS-3 | Content is absent from telemetry by default | Inspection test |
| STU-OBS-4 | Studio's own signals are published: publications, validation failures, app requests and their latency, waiting approvals, scheduler lag | Committed list of instruments |

## 10. Constraints

- .NET 11 and C#; ASP.NET Core; PostgreSQL.
- The web client is React with TypeScript, as the moved client is, and as the consoles of Prism Gateway and Prism-Agents are.
- Microsoft Agent Framework is used through Prism-Agents and Prism AI Workflow. Studio's run-time package references it only where a component's interface exposes its types.
- No dependency points from a component to Studio.

## 11. Out of scope

- An agent runtime, a workflow engine, a model gateway, a retrieval engine or a sandbox. They are the components'.
- Writing agents in code. A developer does that with Prism-Agents, and Studio can publish what it designed beside it.
- Hosting of the suite as a service, billing, and a marketplace.
- Training or fine-tuning of models.
- A general business-process designer. A flow is for work that agents do. A process without AI is written for Prism AI Workflow directly.
- Mobile applications.

## 12. Release criteria for version 1.0

1. Every Must requirement is met and traced to a test ([design 11](../../design/11-traceability-and-plan.md)).
2. The six solution templates of STU-SOL-2 are built in Studio, published and run end to end, the first two with Prism-RAG absent.
3. The Minimal profile starts from published assets, and STU-UX-1 and STU-UX-2 are met on it.
4. The suite's isolation suite passes on `prism_studio`, and the security requirements on a deployment with two workspaces.
5. The architecture test of STU-PLT-1 passes.
6. A solution exported from one deployment imports and runs in another.

## 13. Open questions

| # | Question | This document assumes |
|---|---|---|
| 1 | The product's name in full: "Prism AI Studio", or "Prism AI: Studio" | Prism AI Studio, with the technical name `prism-studio` |
| 2 | Does Studio have named environments (development, production) inside one deployment, or is a second deployment the other environment? | A second deployment, reached by export and import. One deployment has drafts, versions and a live version |
| 3 | Do several people edit one canvas at the same time? | No. One editor at a time, with the conflict rule of STU-SOL-4 |
| 4 | Do schedules and webhooks stay in Studio, or move to Prism AI Workflow as triggers? | They stay in 1.0 (STU-DEP-1, STU-DEP-2) and move when Prism AI Workflow has them |
| 5 | Is the audit store still Prism-Agents', now that Studio is the top layer? | Yes. Studio writes into it and shows it |
| 6 | Does Studio ship on the suite's release train only, or also alone? | On the train only: it is useless without the components |
| 7 | Which of the consoles of the components does Studio replace in the suite's own host? | All three. They stay for a component used alone |
