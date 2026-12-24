# Prism-RAG: Design Changes and Implementation Plan

| | |
|---|---|
| Status | Draft 0.2. A proposal to the owner, adopted into the [simplification plan](prism-suite-simplification-plan.md), draft 0.4, section 5. Nothing in Prism-RAG has been started: its items wait for its release 1.0. Meanwhile Prism Gateway, Prism-Agents and Prism AI Workflow's changes are built against Prism-RAG's current code (sections 3 and 6) |
| Date | 2026-12-24 |
| Parent | [Simplification plan](prism-suite-simplification-plan.md), section 5; [suite architecture](../architecture/prism-suite-architecture.md) |
| Companion | [Changes to Prism AI Workflow](prism-ai-workflow-changes.md) |
| Affects | The component in the folder `Prism-RAG` |

## 1. Purpose

Prism-RAG keeps knowledge and the experience, and hands over the engine room. Its model gateway becomes Prism Gateway, its agent runtime becomes Prism-Agents, and its durable host becomes Prism AI Workflow. This document says what Prism-RAG has to change for that, how each change is designed, and in what work packages and releases it is made.

It gathers three sources into one list:

| Source | What it contributes |
|---|---|
| The [simplification plan](prism-suite-simplification-plan.md), section 5 | The items RG-1 to RG-9. Their identifiers are kept |
| The requirements and the design of [Prism Gateway](../Prism-Gateway/design/08-extraction-and-adoption.md) | The condition GW-ADP-2, and the decision of 2026-12-22 that model access is a component of its own. It revises RG-3 |
| The requirements and the design of [Prism-Agents](../Prism-Agents/design/07-context-memory-and-knowledge.md) | What an agent needs of Prism-RAG's API (CTX-2 to CTX-13), and the conditions PLT-10 to PLT-13 on the extraction |

The items RG-10 to RG-16 are new in this document. The simplification plan took them in its draft 0.4, with the revisions of RG-3 and RG-9.

**The first rule stands.** Prism-RAG 1.0 ships as built, and no simplification touches it before release. Only two kinds of change are placed before 1.0 here: the names that the owner already decided to adopt (RG-2), and confirming and freezing what the release already contains (RG-12, RG-14). Everything else follows the release.

**What this document rests on.** Prism-RAG's runtime code was read on 2026-12-22, before its release, when most of its work packages were in review. Nothing was built or run for this document. Type and table names are those of that reading, and are checked again against the released code before a work package starts.

## 2. Where Prism-RAG stands

| Concern | What exists in Prism-RAG | Its new owner |
|---|---|---|
| Model gateway | The module `PrismRag.Models`: a resolver (`IModelResolver`), a pipeline of decorators, a client cache, four provider plugins, token counters, two conformance kits. No prices and no cost. Its pipeline types are internal | Prism Gateway |
| Connections | Provider instances of a workspace, enabled models, default models and model groups, in the tables `provider_instances`, `instance_models`, `default_models`, `model_groups`, with their screens | Stays, and is supplied to the gateway |
| Usage and quotas | Usage as tokens, units and duration. A quota service that is bound to the platform module | Token and cost accounting: Prism Gateway. Product quotas stay |
| Agent runtime | An agent factory over the framework's chat-client agent, tool wrappers for result limits, timeouts, a loop guard and approval, an MCP connector and pool, context strategies, structured output. No guardrails, no risk classes, no step journal | Prism-Agents |
| Workflow host | A port, `IWorkflowHost`, with a kit of 13 cases. A built-in host on PostgreSQL with the tables `runs`, `run_events`, `pending_requests`, `workflow_checkpoints` and `run_effects`. A host plugin for Prism AI Workflow, with PostgreSQL implementations of seven of that component's twelve stores | Prism AI Workflow |
| Approvals | Approval requests of its own; suspension and resumption in the canvas agent node and the run service | Prism AI Workflow's gates |
| Sandbox | A port, a container provider, a remote provider, an executor host, a kit and escape tests. Executions are one-shot | Prism-Agents |
| Audit | A hash-chained log with verification and export: one chain for a database. No call of the agent runtime writes to it | The audit store that Prism-Agents ships, with a chain for each tenant |
| Outbound guard | A guard and a guarded HTTP client factory | Prism-Agents, held to the same test vectors |
| Protocol adapters | Agent-to-Agent, AG-UI and declarative conversion, over a published-agent type | Prism-Agents, after its version 1.0 |
| Knowledge | Connectors, ingestion, document intelligence, retrieval, memory, compilation, citations | Stays |
| The experience | The web client, the canvas and its compiler, the playground, the tool catalogue and credential screens, channels, identity | Stays |

Names in code, configuration and telemetry are `PrismRag.*`, `PrismRag:` and `prismrag.*` today.

## 3. The changes

*Needs* names what must exist first: `GW-1.0` is a released Prism Gateway, `AG-1.0` a released Prism-Agents, and `PW-PG` the PostgreSQL stores and messaging of Prism AI Workflow ([its changes](prism-ai-workflow-changes.md), FL-1, FL-2 and FL-9). *On 2026-12-24* none of the three is released: Prism Gateway is built as 1.0.0-alpha.1, Prism-Agents is built and in review, and Prism AI Workflow's FL-1, FL-2 and FL-9 are built for its release 1.0.0.

| # | Change | Why | From | Needs | Size |
|---|---|---|---|---|---|
| RG-1 | Ship release 1.0 as built | Protects a release whose work packages are in review | The plan | — | None |
| RG-2 | Before 1.0, adopt the names of the suite contract where a change is still free: the metric and configuration prefixes, the tenant claim, the trace context on outgoing calls | A rename after release is a breaking change. Decided by the owner | The plan | — | Small |
| RG-3 | After 1.0, run assistants and canvas agents on Prism-Agents. Tool governance, the MCP client, guardrails and the agent factory move there. **Revised:** the model gateway pipeline does not move there. It moves to Prism Gateway (RG-10) | One agent runtime in the suite | The plan; PLT-13 | `AG-1.0` | Large |
| RG-4 | The sandbox port, its two providers and the executor host move to Prism-Agents. The administration screen stays. Prism-RAG adopts version 1.1 of the remote protocol when it takes its sandbox from there | One sandbox, and one executor image to patch | The plan; SBX-13 | `AG-1.0` | Medium |
| RG-5 | Prism AI Workflow becomes the default workflow host. The built-in host is retired after one release that offers both. A new decision record replaces ADR-028 | One durable host and one run console. Decided by the owner | The plan | `PW-PG` | Large |
| RG-6 | Approval nodes of the canvas compile to Prism AI Workflow gates. Prism-RAG's own approval records are removed | One approval queue | The plan | `PW-PG` | Medium |
| RG-7 | The hash-chained audit log becomes the audit store that Prism-Agents ships, with a chain for each workspace. Prism-RAG writes its platform events into it | One audit trail for a deployment | The plan; SEC-13 to SEC-15 | `AG-1.0` | Medium |
| RG-8 | The Agent-to-Agent, AG-UI and declarative adapters move to Prism-Agents. Prism-RAG maps their routes | One set of protocol adapters | The plan | After `AG-1.0` | Small |
| RG-9 | Rewrite the suite pages in `Prism-RAG/Prism-RAG/docs/Prism-AI`. **Revised:** for four components, not three | They describe two products | The plan | — | Small |
| RG-10 | Chat, embedding and reranking models are obtained from Prism Gateway. The module's pipeline, resolver and provider plugins are removed after one release that offers both paths. Provider instances, default models and model groups stay, and reach the gateway through its interface for a host's own connections | One model gateway in the suite | GW-ADP-2 | `GW-1.0` | Large |
| RG-11 | Usage, cost and the quotas for tokens and cost come from the gateway's ledger. Prism-RAG's usage screens read it. Its own quotas keep what is the product's: documents, storage, runs | One ledger for the deployment, whichever product made the call | GW-USE-4, GW-QTA-4 | `GW-1.0` | Medium |
| RG-12 | The retrieval routes, the memory routes and the MCP server are a published contract: a versioned OpenAPI description, a .NET client `PrismAI.RAG.Client` generated from it, and a statement of what a minor version may change | Prism-Agents connects to Prism-RAG through that contract and tests itself against the published description | CTX-2, CTX-12 | — | Small |
| RG-13 | Retrieval runs under the identity it is given: an end user's access token, so that dataset permissions and document access lists apply, or a workspace's API key. A user's memory can be deleted through the API | An agent answers as the user who asked, and forgets what a user asks to be forgotten | CTX-5, CTX-9 | — | Small |
| RG-14 | Release 1.0 is a fixed point for extraction: a tag, the conformance kits published as they stand at that commit, and a trial branch on which Prism-RAG's own suites run against Prism-Agents and Prism Gateway | Each extracted part must pass the kit it passed here. A moving source cannot be the acceptance test | PLT-10 to PLT-13; GW-PLT-10 | — | Small |
| RG-15 | The PostgreSQL stores for Prism AI Workflow that Prism-RAG's host plugin holds are handed to that component, and the plugin then references its package | The stores have one home, and Prism-Agents gets the same ones | FL-1 | — | Small |
| RG-16 | What is in flight is carried across each switch: runs that are suspended, approvals that are pending, usage history, and the audit chain | An upgrade must not lose a waiting run or break a chain that an auditor verifies | — | — | Medium |

**Found since, by Prism-Agents' work** (*added 2026-12-24*). Prism-Agents connects to Prism-RAG's current code through `PrismAI.RAG.Client` 0.1.0, and its [implementation status](../Prism-Agents/implementation/STATUS.md), section 2, records four gaps, each with an interim measure in Prism-Agents. They belong to items here:

| Gap | What is missing in Prism-RAG | Item |
|---|---|---|
| `RAG-META` | A REST route that finds documents by their metadata, and one that reads named chunks with their neighbours. The MCP tools have both; the REST API has neither | RG-12: the inventory of R0.2 marks them missing, and a 1.0.x release may add them |
| `RAG-USER` | The REST API describes a browser session and an API key, and not an end user's access token from an identity provider | RG-13 |
| `RAG-FORGET` | A route that deletes what the memories hold of one end user; today items are forgotten one at a time | RG-13 |
| `RAG-TRIAL` | A branch on which Prism-RAG's runtime is replaced by Prism-Agents and Prism Gateway, and its own suites run. It needs Prism-RAG on .NET 11 and Agent Framework 1.29 | RG-14 |

**Stays in Prism-RAG, because it is the product:** the provider instances of a workspace, default models, the playground, the tool catalogue and credential screens, the canvas compiler, citations, speech and document recognition.

**Does not change:** connectors, ingestion, document intelligence, retrieval, memory, compilation, the web client, channels and identity.

## 4. Design of the changes

### 4.1 The suite's names (RG-2)

| Name | Today | After |
|---|---|---|
| Configuration root | `PrismRag:` | `Prism:Rag:`, with the old root read as an alias for one major version |
| Metrics | `prismrag.*` | `prism.rag.*` |
| Activity sources and meters | `PrismRag.*` | `Prism.Rag.*` |
| Span and log attributes | Its own names for the workspace and the run | `prism.tenant.id`, with the workspace identifier as its value; `prism.run.id`; `prism.session.id` |
| The tenant claim | Its own | `tenant_id`, with the workspace identifier as its value |
| Outgoing calls | — | The W3C trace context, on every call to another component and to a provider |
| Packages | — | `PrismAI.RAG`, `PrismAI.RAG.Client`, `PrismAI.RAG.Cli`, `PrismAI.RAG.Plugins.Sdk`, as the simplification plan's SU-6 decided |

Namespaces, projects and the database keep their names. The change is made before 1.0 because nothing has been published under the old names.

### 4.2 Models through Prism Gateway (RG-10)

The design is in [Prism Gateway 08](../Prism-Gateway/design/08-extraction-and-adoption.md), section 8. In Prism-RAG it comes to two classes and a setting.

| Part | Design |
|---|---|
| `GatewayModelResolver` | Prism-RAG's `IModelResolver` over `IModelGateway`, so that no call site changes. The workspace becomes the tenant. A null model becomes the default of its kind. The three-part reference `model@instance@provider` becomes `connection/model`, where the connection is named by the provider instance. `ModelUse` maps to the gateway's, with the resource and the user as tags. Ingestion keeps the background lane |
| `WorkspaceConnectionSource` | The gateway's `IConnectionSource` over Prism-RAG's own tables: a provider instance is a connection of origin `Host`, whose version is the instance's credential version and update time; an enabled model is a descriptor; a default model is a default; a model group is a route |
| Host interfaces | Prism-RAG's secret store is registered as the gateway's `ISecretProvider`, its outbound guard as `IEndpointGuard`, its redactor as `IRedactor`, and its authorisation as `IGatewayAuthorizer`. Content capture stays under the workspace's switch |
| The setting | `Prism:Rag:Models:Path`, `builtin` or `gateway`. In the first release both exist and `builtin` is the default. In the next, `gateway` is the only path and the setting is removed |
| The static scope | Prism-RAG's resolver reads the workspace from a static scope. That ends at the adapter: the gateway is always given the tenant as an argument |
| What is not served by the gateway | Speech recognition, speech synthesis and document recognition stay with Prism-RAG's own factories, as they are today |
| The architecture rule | The existing rule, that model clients are obtained only from the model resolver, keeps holding, now through the adapter |

### 4.3 Usage, cost and quotas (RG-11)

| Topic | Design |
|---|---|
| Records | On the gateway path, a model call's usage record is the gateway's. Prism-RAG writes none of its own for model calls |
| Screens | The usage screens read `IUsageReader`: sums by day, model and feature for a workspace, and across workspaces for an operator with the permission. Cost appears where the operator has set prices, and is shown as unknown, never as zero, where not |
| Quotas | Quotas for tokens and cost are the gateway's, set through `IGatewayAdministration` from Prism-RAG's administration screen. Prism-RAG's quota service keeps its other counters |
| History | Usage recorded before the switch stays in Prism-RAG's tables and is shown beside the ledger's, read-only, until its retention ends. It is not copied into the ledger, whose records carry a price version that old records never had |

### 4.4 The published API (RG-12, RG-13)

| Topic | Design |
|---|---|
| The contract | The retrieval routes, the memory routes and the MCP server, with their request and response shapes, in a versioned OpenAPI description that is published with each release |
| The client | `PrismAI.RAG.Client`, generated from that description, with no dependency on any other Prism-RAG package |
| Stability | A minor release may add a route, an optional request field and a response field. It may not remove or rename one, or change a type. A test compares each build's description with the last released one and fails on a breaking difference |
| Identity | A retrieval or memory request carries either an end user's access token or a workspace's API key. Under a user's token, dataset permissions and document access lists apply. Under a key, the key's own scope applies. The response says which identity was used. The MCP server takes a key, and the documentation says so |
| Forgetting | A route deletes the memory of one user in one workspace, and reports what was removed |
| In process | Inside a Prism-RAG host, Prism-RAG's own knowledge and memory context providers can be registered with Prism-Agents directly, with no HTTP hop (CTX-13) |

Whether the released API already has every part of this is the first thing work package R0.2 establishes. What is missing is added in a 1.0.x release, as an addition and never as a change.

### 4.5 Prism AI Workflow as the default host (RG-5, RG-6, RG-15)

| Topic | Design |
|---|---|
| The stores | The seven PostgreSQL stores in the host plugin move to the Prism AI Workflow component, where they become the base of its store package. The plugin then references `PrismAI.Workflow.Stores.PostgreSql` and `PrismAI.Workflow.Messaging.PostgreSql`, and holds no store of its own |
| The plugin | It keeps implementing `IWorkflowHost` over Prism AI Workflow, and keeps passing the kit of 13 cases |
| The default | `Plugins:WorkflowHost:Provider` is `prismworkflow` by default in the first release that has the stores, and `inprocess` remains available. In the next release the built-in host is removed |
| The decision record | A new record replaces ADR-028: the workflow host is Prism AI Workflow, and the port remains as the seam for tests |
| Approvals | An approval node of the canvas compiles to a gate of Prism AI Workflow with its assignees, quorum and expiry. The approvals screen reads Prism AI Workflow's queue. Prism-RAG's own approval records are removed |
| The run console | The console reads instances, events and approvals from Prism AI Workflow. The `runs` table stays as Prism-RAG's own record of what a run was for: its definition, its trigger, its session |

### 4.6 Prism-Agents as the runtime (RG-3, RG-4, RG-7, RG-8)

| Topic | Design |
|---|---|
| Assistants and canvas agents | An assistant and a canvas agent node become an agent definition of Prism-Agents, built from what Prism-RAG stores: instructions, the model, tools, knowledge, memory, limits. The definition's version is the hash of that configuration |
| Sub-agents | A sub-agent, which is a child run of a published canvas today, becomes a delegation of Prism-Agents, under the parent's budget |
| Tools | The tool catalogue and the credential screens stay. A tool of the catalogue becomes a tool of Prism-Agents with a risk class, which the catalogue gains as a field with a conservative default. MCP servers of a workspace are registered with Prism-Agents' MCP client |
| Knowledge and memory | In process, through the providers of section 4.4. Citations stay Prism-RAG's, built from the sources that Prism-Agents reports with a run's result |
| The sandbox | The sandbox port, both providers and the executor host come from Prism-Agents. The administration screen configures them. The executor is deployed at protocol 1.1, and a protocol 1.0 executor is refused unless the workspace allows it |
| The audit trail | Prism-RAG's audit writer is replaced by Prism-Agents' audit store, with one chain for each workspace. Platform events (sign-in, permission changes, dataset operations) are written into the same trail through its interface. The old chain is closed with a final record, and remains verifiable as an archive (section 4.7) |
| Protocol adapters | The three adapters come from Prism-Agents' packages. Prism-RAG maps their routes and supplies the published agents. This follows Prism-Agents 1.0, because two of the adapters are on preview packages |
| What Prism-RAG gains | Guardrails, risk classes, an audit record for every tool call and sandbox execution, a step journal with replay, and prices and cost. None of these exists in its runtime today |
| Parity | Prism-RAG's own test suites run on both runtimes for one release (PLT-13). A behaviour that differs is fixed, or recorded as a deliberate difference with its reason |

### 4.7 What is in flight (RG-16)

| In flight at a switch | Rule |
|---|---|
| A run on the built-in host, running | It finishes on the built-in host. In the release that has both hosts, a new run starts on the default host, and each run stays on the host that started it |
| A run on the built-in host, suspended for an approval or for input | It stays answerable on the built-in host for the whole release that has both. The release that removes the built-in host refuses to migrate while such runs exist, lists them, and offers to expire them |
| A pending approval of Prism-RAG's own | As the run it belongs to |
| A session | Its history is Prism-RAG's own data and is unaffected. Its next run starts on the new runtime |
| Usage history | Section 4.3 |
| The audit chain | The global chain receives one closing record that names the first sequence of each workspace's new chain. An export of the old chain still verifies. The independent verifier accepts both forms |
| Checkpoints of the built-in host | Not migrated. They are deleted with the built-in host's tables, once no run needs them |

## 5. Implementation plan

Work packages follow the format of the suite's other plans. Sizes are S (up to 3 days), M (up to 1 week), L (up to 2 weeks), for one engineer who knows the product. Tests are written first. Prism-RAG has a plan and conventions of its own: each work package here becomes a work package of that plan when it is accepted, under its rules.

| Phase | Release | Content | Work packages | Engineer-weeks | Needs |
|---|---|---|---|---|---|
| R0 | 1.0 | Names, the published API, the fixed point | 4 | 3 | — |
| R1 | The first release after 1.0 | Models through Prism Gateway, both paths | 5 | 4 | `GW-1.0` |
| R2 | The same | Prism AI Workflow as the default host | 5 | 4.5 | `PW-PG` |
| R3 | The same | Prism-Agents as the runtime, both paths | 8 | 9.5 | `AG-1.0` |
| R4 | The release after that | One path: the duplicates are removed | 5 | 4 | R1 to R3 released |
| **Total** | | | **27** | **25** | |

R1, R2 and R3 are independent of one another and can ship in one release or in three, as their prerequisites arrive. R4 follows a release in which the new path was the default for each. The simplification plan's rule holds throughout: delete only after parity is proven.

### Phase R0 — Before release 1.0

#### R0.1 — The suite's names

**Changes:** RG-2 · **Depends on:** — · **Size:** M

| Code | Tests |
|---|---|
| Options bound from `Prism:Rag:`, with `PrismRag:` as an alias that warns once. Meters, activity sources and metric names under the new prefixes. The attributes `prism.tenant.id`, `prism.run.id` and `prism.session.id` on spans and log scopes. The claim `tenant_id`. Trace context on every outgoing call. The package identifiers of section 4.1 | `ConfigurationAliasTests`: the new root wins, the old still works · `TelemetryNamesTests`: the committed list of instruments and attributes · `SuiteContractNamesTests`: the names equal the suite contract's · `TraceContextTests`: an outgoing call carries the caller's trace |

**Done when:** nothing is published under a name that the suite contract will later ask to change.

#### R0.2 — The published API and its client

**Changes:** RG-12 · **Depends on:** — · **Size:** M

| Code | Tests |
|---|---|
| An inventory of the retrieval routes, the memory routes and the MCP server as built, against what Prism-Agents' design calls ([its design 07](../Prism-Agents/design/07-context-memory-and-knowledge.md), sections 6.4 to 6.7). The OpenAPI description published as a release asset. `PrismAI.RAG.Client` generated from it. A stability rule and its check in the pipeline | `ApiDescriptionTests`: the description is generated from the routes and matches the committed one · `ApiCompatibilityTests`: a breaking difference from the last released description fails · `ClientContractTests`: the generated client calls each route against a test host |

**Done when:** the inventory is recorded, with each operation that Prism-Agents needs marked present or missing, and the client package is produced by the release pipeline.

#### R0.3 — Identity on retrieval, and forgetting a user's memory

**Changes:** RG-13 · **Depends on:** R0.2 · **Size:** S

| Code | Tests |
|---|---|
| Where the inventory of R0.2 finds them missing: a user's access token accepted on the retrieval and memory routes, with dataset permissions and document access lists applied; the identity used, in the response; a route that deletes one user's memory in a workspace. Additions only | `RetrievalIdentityTests`: a user sees only what its permissions allow · a key sees what its scope allows · the response names the identity · `MemoryDeletionTests`: a user's memory is removed and another user's is not |

**Done when:** an agent of Prism-Agents can retrieve as the user who asked, and a user's deletion request reaches Prism-RAG's memory.

#### R0.4 — The fixed point

**Changes:** RG-1; RG-14 · **Depends on:** — · **Size:** S

| Code | Tests |
|---|---|
| The release tag. The conformance kits for models, tools and the sandbox, the module tests of the model gateway, the escape tests and the outbound guard's vectors, published at that commit as a source archive with a manifest of hashes. A note of the commit in the suite's documentation | A check that the archive's hashes match the tagged tree |

**Done when:** release 1.0 is published, and the extraction work of Prism Gateway and Prism-Agents can name one commit as its source.

### Phase R1 — Models through Prism Gateway

#### R1.1 — The source of connections

**Changes:** RG-10 · **Depends on:** `GW-1.0` · **Size:** M

| Code | Tests |
|---|---|
| `WorkspaceConnectionSource`, over `provider_instances`, `instance_models`, `default_models` and `model_groups`, as section 4.2 maps them. The connection's version from the credential version and the update time | The gateway's `ConnectionSourceConformance` · `WorkspaceConnectionSourceTests`: an instance, its models, a default and a group each appear as the gateway expects · a changed credential changes the version · one workspace never sees another's instances |

**Done when:** the gateway resolves a model of a workspace from Prism-RAG's own tables.

#### R1.2 — The resolver over the gateway

**Changes:** RG-10 · **Depends on:** R1.1 · **Size:** M

| Code | Tests |
|---|---|
| `GatewayModelResolver`, with the translation of references, uses, lanes and capabilities. The setting `Prism:Rag:Models:Path`. Speech and document recognition still served by Prism-RAG's own factories | `GatewayModelResolverTests`: each member of `IModelResolver` · a null model resolves the default · the workspace is the tenant · ingestion calls use the background lane · the module's existing resolver tests, on the gateway path |

**Done when:** every call site of Prism-RAG obtains its chat, embedding and reranking models through the gateway when the setting says so, with no change to the call site.

#### R1.3 — The gateway's host interfaces

**Changes:** RG-10 · **Depends on:** R1.2 · **Size:** S

| Code | Tests |
|---|---|
| Adapters that register Prism-RAG's secret store, outbound guard, redactor and authorisation behind the gateway's interfaces. The workspace's content-capture switch mapped to the tenant's | `GatewayHostInterfaceTests`: a provider instance's credential is fetched through the secret store · a workspace's own endpoint passes Prism-RAG's guard · redaction applies on the gateway path · a management operation needs Prism-RAG's permission |

**Done when:** the gateway path honours the same credentials, guard, redaction and permissions as the built-in path.

#### R1.4 — Usage, cost and quotas from the ledger

**Changes:** RG-11 · **Depends on:** R1.2 · **Size:** M

| Code | Tests |
|---|---|
| The usage screens and their API over `IUsageReader`, with history from the old tables beside it. Token and cost quotas set through `IGatewayAdministration`. Prices in the operator's settings. The gateway's migrations applied by Prism-RAG's own migrator | `UsageScreenTests`: sums by day, model and feature for a workspace · an unknown cost is shown as unknown · history and ledger appear together · `QuotaAdministrationTests`: a quota set on the screen refuses a call on the gateway path |

**Done when:** an administrator sees usage and cost for a workspace from one place, whichever product made the call.

#### R1.5 — Both paths in the pipeline

**Changes:** RG-10 · **Depends on:** R1.3, R1.4 · **Size:** S

| Code | Tests |
|---|---|
| A pipeline matrix that runs the suites that touch models on both values of the setting | Every suite that calls a model, on both paths · the architecture rule on model clients, on both |

**Done when:** a release can ship with both paths, each proved by the same suites.

### Phase R2 — Prism AI Workflow as the default host

#### R2.1 — The stores are handed over

**Changes:** RG-15 · **Depends on:** — · **Size:** M

| Code | Tests |
|---|---|
| The seven PostgreSQL stores and their tests moved out of `PrismRag.Plugins.WorkflowHost.PrismWorkflow` into the Prism AI Workflow component, in a change of their own. The plugin then references that component's packages | The plugin's existing tests, unchanged, against the packages · Prism AI Workflow's store contracts on the moved stores, in that component |

**Done when:** the plugin holds no store, and Prism AI Workflow's own work on its store package starts from the moved code.

#### R2.2 — The plugin on the released host

**Changes:** RG-5 · **Depends on:** R2.1, `PW-PG` · **Size:** M

| Code | Tests |
|---|---|
| The plugin on Prism AI Workflow's released store and messaging packages, in the schema `prism_workflow`, with the tenant scope set from the workspace. Prism AI Workflow's migrations applied by Prism-RAG's migrator | `PrismWorkflowHostConformance`: all 13 cases of the kit, with no case skipped · two replicas, on PostgreSQL alone |

**Done when:** the kit passes on the plugin with no service but PostgreSQL.

#### R2.3 — The default host, and the decision record

**Changes:** RG-5 · **Depends on:** R2.2 · **Size:** S

| Code | Tests |
|---|---|
| The default of `Plugins:WorkflowHost:Provider` becomes `prismworkflow`. A decision record that replaces ADR-028. The run console reads instances and events from Prism AI Workflow | The run suites on both providers · `RunConsoleTests`: a run on either host is shown |

**Done when:** a new installation runs on Prism AI Workflow without setting anything.

#### R2.4 — Approval nodes compile to gates

**Changes:** RG-6 · **Depends on:** R2.2 · **Size:** M

| Code | Tests |
|---|---|
| The canvas compiler emits a gate of Prism AI Workflow for an approval node, with assignees, quorum and expiry. The approvals screen reads Prism AI Workflow's queue, for the workspace | `ApprovalNodeCompilationTests`: each option of the node maps to its gate setting · `ApprovalScreenTests`: a pending approval appears, is decided, and resumes the run · a workspace never sees another's approvals |

**Done when:** an approval in a canvas is an approval in Prism AI Workflow's queue.

#### R2.5 — Runs in flight

**Changes:** RG-16 · **Depends on:** R2.3 · **Size:** M

| Code | Tests |
|---|---|
| Each run records the host that started it, and is answered, observed and cancelled there. A command that lists the runs still on the built-in host, and can expire them | `HostAffinityTests`: after the default changes, a suspended run of the built-in host is answered there and completes · a new run starts on the new default · the listing command reports exactly the runs that remain |

**Done when:** changing the default host loses no run and strands none.

### Phase R3 — Prism-Agents as the runtime

#### R3.1 — Assistants on Prism-Agents

**Changes:** RG-3 · **Depends on:** `AG-1.0`, R1.2 · **Size:** L

| Code | Tests |
|---|---|
| A builder from an assistant's stored configuration to an agent definition of Prism-Agents. The setting `Prism:Rag:Agents:Runtime`, `builtin` or `prism-agents`. Run events of Prism-Agents mapped to the events the web client reads. Limits and budgets from the workspace's settings | `AssistantDefinitionTests`: each option of an assistant reaches the definition, and the same configuration gives the same version · the assistant suites of Prism-RAG, on both runtimes |

**Done when:** an assistant answers through Prism-Agents with the setting on, and the web client cannot tell the difference except by what is new.

#### R3.2 — Canvas agents and sub-agents

**Changes:** RG-3 · **Depends on:** R3.1, R2.2 · **Size:** L

| Code | Tests |
|---|---|
| The canvas agent node compiles to an agent node of Prism-Agents inside the workflow. A sub-agent becomes a delegation under the parent's budget. Tool-call approvals are raised by Prism-Agents into the same queue as the canvas's gates | `CanvasAgentNodeTests`: a canvas with an agent node runs, suspends for a tool approval and resumes · `SubAgentTests`: a sub-agent is a child run with lineage and one budget · the canvas suites, on both runtimes |

**Done when:** a published canvas with agents runs on Prism-Agents and Prism AI Workflow end to end.

#### R3.3 — Tools and MCP servers

**Changes:** RG-3 · **Depends on:** R3.1 · **Size:** M

| Code | Tests |
|---|---|
| A tool of the catalogue becomes a tool of Prism-Agents: descriptor, schema, credential, and a risk class, which the catalogue gains as a field. A workspace's MCP servers are registered with Prism-Agents' MCP client. Prism-RAG's own wrappers for result limits, timeouts and approval are no longer applied on this path | `CatalogueToolTests`: each catalogue tool runs through Prism-Agents' pipeline with its credential · a tool with no risk class set takes the conservative default · `McpServerTests`: a workspace's server and its credential are used for that workspace only |

**Done when:** every tool call of an assistant passes Prism-Agents' one pipeline.

#### R3.4 — Knowledge and memory in process

**Changes:** RG-3; RG-12 · **Depends on:** R3.1 · **Size:** M

| Code | Tests |
|---|---|
| Prism-RAG's knowledge and memory context providers registered with Prism-Agents inside the host. Citations built from the sources that a run's result reports | `InProcessKnowledgeTests`: retrieval applies the asking user's permissions with no HTTP hop · the passages are journalled by Prism-Agents · `CitationTests`: the citations of an answer equal those of the built-in runtime for the same sources |

**Done when:** an assistant's answers cite as they do today.

#### R3.5 — The sandbox from Prism-Agents

**Changes:** RG-4 · **Depends on:** R3.3 · **Size:** M

| Code | Tests |
|---|---|
| The code tool of an assistant uses Prism-Agents' sandbox port and providers. The administration screen configures the provider, the minimum isolation and the limits. The executor is deployed from Prism-Agents' image at protocol 1.1 | `SandboxAdministrationTests`: each setting of the screen reaches the policy · Prism-Agents' `TCK-SANDBOX` on the configured provider · a protocol 1.0 executor is refused unless the workspace allows it |

**Done when:** code that an assistant wrote runs in Prism-Agents' sandbox, with an audit record for each execution.

#### R3.6 — One audit trail

**Changes:** RG-7; RG-16 · **Depends on:** R3.1 · **Size:** M

| Code | Tests |
|---|---|
| Prism-Agents' audit store registered in the host, with a chain for each workspace. Platform events written through its interface. The old chain closed with a record that names where each workspace's new chain begins. Verification and export for both forms | `PlatformAuditTests`: each platform event is one record in the workspace's chain · `ChainHandoverTests`: the old chain verifies up to its closing record, and each new chain from its first · an export that spans the handover verifies |

**Done when:** an auditor verifies one trail for a workspace, before and after the change.

#### R3.7 — Protocol adapters

**Changes:** RG-8 · **Depends on:** R3.2, and Prism-Agents' adapter packages · **Size:** S

| Code | Tests |
|---|---|
| The three adapters taken from Prism-Agents' packages, with Prism-RAG's routes and its published agents | The adapter suites of Prism-RAG, against the packages |

**Done when:** a published agent answers over each protocol through Prism-Agents' adapters.

#### R3.8 — Parity

**Changes:** RG-3; RG-14 · **Depends on:** R3.1 to R3.6 · **Size:** M

| Code | Tests |
|---|---|
| A pipeline matrix that runs Prism-RAG's suites on both values of the runtime setting. A list of deliberate differences, each with its reason | Every suite that runs an assistant or a canvas, on both runtimes · the list is reviewed |

**Done when:** Prism-RAG's own suites pass on Prism-Agents, which is the verification of PLT-13.

### Phase R4 — One path

#### R4.1 — The model gateway is removed

**Changes:** RG-10 · **Depends on:** a release in which the gateway path was the default · **Size:** S

| Code | Tests |
|---|---|
| The module's pipeline, resolver, client cache and provider plugins are deleted. The contracts that call sites use, and the tables of instances, models, defaults and groups, stay. The setting is removed | The model suites, on the one path · the architecture rule still holds |

**Done when:** Prism-RAG holds no code that makes a provider's client.

#### R4.2 — The built-in host and its approvals are removed

**Changes:** RG-5; RG-6; RG-16 · **Depends on:** R2.5, and no run left on the built-in host · **Size:** M

| Code | Tests |
|---|---|
| The built-in workflow host, its checkpoint store and Prism-RAG's own approval records are deleted. The migration refuses to run while a run remains on the built-in host | `RemovalGuardTests`: the migration stops and lists the runs that remain · after they are expired, it completes |

**Done when:** one durable host and one approval queue remain.

#### R4.3 — The runtime, the sandbox and the adapters are removed

**Changes:** RG-3; RG-4; RG-7; RG-8 · **Depends on:** R3.8 released · **Size:** M

| Code | Tests |
|---|---|
| The agent factory and its wrappers, the MCP connector, the sandbox projects and the executor host, the audit writer, the outbound guard's own copy and the adapter projects are deleted. Their screens, the catalogue and the canvas compiler stay | The whole suite, on the one path |

**Done when:** the count of duplicates in section 9 of the simplification plan is reached for Prism-RAG.

#### R4.4 — The database

**Changes:** RG-16 · **Depends on:** R4.1 to R4.3 · **Size:** M

| Code | Tests |
|---|---|
| Migrations that drop `run_events`, `pending_requests`, `workflow_checkpoints` and `run_effects`, the approval tables and the old usage tables once their retention has ended. The old audit chain stays, read-only. Each drop is a migration of its own, one release after the code stopped reading the table | `UpgradeTests`: an installation of 1.0 with data upgrades through each release to the end · no step loses a session, a run's record or a verifiable audit export |

**Done when:** an installation that started at 1.0 reaches the simplified schema by its ordinary upgrades.

#### R4.5 — Documents

**Changes:** RG-9 · **Depends on:** — · **Size:** S

| Code | Tests |
|---|---|
| The suite pages under `docs/Prism-AI`, rewritten for four components. Prism-RAG's design documents and its plan revised for what moved out. Decision records for each adoption | The documentation build: links resolve, and no page describes a feature as Prism-RAG's that another component owns |

**Done when:** Prism-RAG's documents describe the product it has become.

## 6. Risks

| Risk | Sign that it is happening | Response |
|---|---|---|
| The released API lacks something an agent needs | The inventory of R0.2 marks an operation missing | Add it in a 1.0.x release, as an addition. Prism-Agents' knowledge phase waits for that release, and its other phases do not |
| Two paths for a release diverge | A suite passes on one value of a setting and fails on the other | Both run in the pipeline on every pull request. The built-in path receives no feature |
| A behaviour of the built-in runtime has no equivalent | The parity run of R3.8 finds a failing suite with no fix in Prism-Agents | Record it. Either Prism-Agents gains it, or the owner accepts the difference. Nothing is deleted before one or the other |
| Suspended runs keep the built-in host alive | The listing of R2.5 never empties | The removal release sets a date, announces it, and expires what remains |
| The audit handover is disputed | A verifier rejects an export that spans it | The independent verifier is updated and tested before the handover ships |
| Prism-RAG 1.0 slips | Phase R0 runs long | The other components do not wait: by the owner's decision of 2026-12-23 they are built against Prism-RAG's current code, and each extracted part is checked again at the release |
| Prism-RAG drifts from what was extracted | A part changes in Prism-RAG before release 1.0, and its parity check fails at the re-check | The tag and the trial branch of RG-14; a change to an extracted part is announced to the component that took it |

## 7. Decisions for the owner

| # | Decision | This document assumes |
|---|---|---|
| 1 | Does the model gateway move to Prism Gateway, and not to Prism-Agents as the simplification plan's RG-3 first said? | Decided: the owner decided on 2026-12-22 that model access is a component of its own (Prism Gateway's G1). The simplification plan records it as its decision 4, and its draft 0.4 revises RG-3 |
| 2 | Where do a workspace's connections live when Prism-RAG is the host? It is open question 3 of Prism Gateway's requirements | In Prism-RAG's own tables, supplied through `IConnectionSource` |
| 3 | Is the configuration root `Prism:Rag:`, and are the metric and source prefixes `prism.rag.*` and `Prism.Rag.*`? | Yes. The suite contract, when it is published, fixes them |
| 4 | Do R1, R2 and R3 ship in one release after 1.0, or as each prerequisite arrives? | As each arrives. They do not depend on one another |
| 5 | Is usage history copied into the gateway's ledger? | No. It is shown beside it until its retention ends |
| 6 | May a 1.0.x release add to the published API what the inventory finds missing? | Yes, as additions only |
