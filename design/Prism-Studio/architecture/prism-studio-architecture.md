# Prism AI Studio: Architecture

| | |
|---|---|
| Status | Draft 0.1. A proposal to the owner |
| Date | 2026-12-24 |
| Satisfies | [System requirements](../product/requirements/system-requirements.md), draft 0.1 |
| Detail | [Design documents](../design/README.md) 01 to 11 |
| Rests on | The code of Prism Gateway, Prism AI Workflow, Prism-Agents and Prism-RAG as read on 2026-12-24. Type and route names of those components are theirs, and are checked again before a work package starts |

## 1. Summary

Prism AI Studio is the top layer of the Prism AI suite. It is the only component with a product experience, and the only one that knows about all the others.

It has three parts, which can run in one process or apart.

| Part | Its job | Runs |
|---|---|---|
| **Design** | Accounts and workspaces, solutions and their canvases, the catalogue, validation, compilation, publication | When someone builds |
| **Runtime pack** | Hands published artefacts to the components through their own source interfaces, and supplies the node pack that flows are made of | Inside whatever process runs agents and workflows |
| **Apps** | Serves published apps to end users: chat, API, webhooks, schedules, channels | When a solution is used |

The idea that holds the architecture together is **publication as the only hand-over**. A builder edits a draft. Publishing compiles it into immutable artefacts, each in the form its component understands, and stores them in one transaction. From then on the components resolve those artefacts themselves, by tenant, name and version, on any replica and after any restart. The design part is not on the path of a run.

Studio adds no engine. An agent runs in Prism-Agents, a flow in Prism AI Workflow, a model call passes Prism Gateway, and knowledge comes from Prism-RAG when the solution has a context layer. Studio's own code is identity, design, compilation, delivery and screens.

## 2. The suite with Studio in it

```mermaid
flowchart TB
    subgraph L5["Experience and composition"]
        STU["Prism AI Studio\nworkspaces · canvas · catalogue · publish · apps · operate"]
    end
    subgraph L4["Agents"]
        AG["Prism-Agents\nagent loop · tools · MCP · guardrails · sandbox · audit"]
    end
    subgraph L3["Runs and context"]
        WF["Prism AI Workflow\ndurable runs · gates · approval queue · events"]
        RAG["Prism-RAG (optional)\ndatasets · templates · retrieval strategies · memory"]
    end
    subgraph L2["Model access"]
        GW["Prism Gateway\nconnections · routes · retry · usage · cost · quotas"]
    end
    STU -->|S12| AG
    STU -->|S13| WF
    STU -.->|S14, optional| RAG
    STU -->|S11| GW
    AG -->|S1, S6| WF
    AG -.->|S2| RAG
    AG -->|S8| GW
    WF -->|S9| GW
    RAG -->|S10| GW
```

*Figure 1. Five components in four layers. Solid arrows are in-process seams, dotted ones can be HTTP. Seams S1 to S10 are the suite architecture's; S11 to S14 are new.*

| Layer | Component | The question it answers |
|---|---|---|
| Experience and composition | Prism AI Studio | What did we build, who may use it, and is it working? |
| Agents | Prism-Agents | What may this agent do, and what did it do? |
| Runs | Prism AI Workflow | Did this run finish, and who approved each step? |
| Context | Prism-RAG | What does our content say, and where? |
| Model access | Prism Gateway | Which model, for whom, at what cost? |

Dependencies point down. Studio references every component, and no component references Studio. Prism-RAG is drawn optional because it is: decision S2 of the requirements makes a solution complete without a context layer.

This changes the [suite architecture](../../architecture/prism-suite-architecture.md), which has four components and Prism-RAG on top. The [Prism-RAG change document](../../design-changes/prism-rag-changes.md), section 8, lists every place.

## 3. Principles

1. **Design, publish, operate. Never run.** If a feature needs a loop over a model, a durable wait, a provider's client or a search index, it belongs to a component, and Studio asks for it there.
2. **Publication is the only hand-over.** Nothing a builder does reaches a run except through an immutable published artefact.
3. **The components resolve; Studio does not push.** A component finds a published artefact through the source interface it already has. Studio calls a component's management interface only for what is a setting of the tenant, and for a context layer's templates, which Prism-RAG stores itself.
4. **The palette is data.** What can be drawn comes from catalogues that the installed components serve. Studio's client knows node shapes, not node kinds.
5. **Context is optional everywhere.** Every reference to Prism-RAG goes through one plane that may be absent. A test runs all of Studio without it.
6. **Narrowing only.** The deployment sets what is allowed, a workspace narrows it, a design narrows it again. A publication is checked against all three.
7. **One identity, passed down.** Studio authenticates a person. Every call to a component carries that person's workspace and principal, and nothing more than they may do.
8. **Move, do not rewrite.** Version 1.0 is the experience that Prism-RAG built, on the runtimes the suite built since.
9. **Untrusted by default.** Document content, model output and tool results are data in the client and in every prompt Studio assembles.

## 4. Logical view

```mermaid
flowchart LR
    subgraph Client["Web client (React)"]
        ED[Canvas editor]
        SC[Catalogue and context screens]
        OP[Operate screens]
        CH[Chat and search pages]
    end

    subgraph Design["Design part"]
        ID[Identity and workspaces]
        SO[Solutions and drafts]
        CA[Catalogue]
        VA[Validation]
        CO[Compilers]
        PU[Publication]
        OPS[Operate]
    end

    subgraph Store["PostgreSQL · schema prism_studio"]
        DR[(drafts, versions)]
        AR[(published artefacts)]
        AP[(apps, sessions)]
    end

    subgraph Runtime["Runtime pack"]
        AS[Agent source]
        WS[Workflow source]
        NP[Node pack]
        RS[Catalogue resolvers:\ntools · guardrails · skills]
    end

    subgraph Apps["Apps part"]
        CE[Chat and API endpoints]
        TR[Schedules and webhooks]
        CN[Channels]
    end

    subgraph Planes["Planes"]
        MP[Model plane]
        AGP[Agent plane]
        RP[Run plane]
        CP[Context plane · optional]
    end

    ED & SC & OP --> Design
    CH --> Apps
    SO --> DR
    PU --> AR
    Apps --> AP
    AS & WS --> AR
    Design --> Planes
    Apps --> Planes
    MP --> GW[Prism Gateway]
    AGP --> AG[Prism-Agents]
    RP --> WF[Prism AI Workflow]
    CP -.-> RAG[Prism-RAG]
    AG -->|IAgentDefinitionSource| AS
    WF -->|IWorkflowDefinitionSource| WS
    WF --> NP
```

*Figure 2. The three parts, the store between them, and the planes to the components. The two arrows at the bottom point upward on the page only: the components call interfaces of their own, which the runtime pack implements.*

| Element | Responsibility | Design |
|---|---|---|
| Identity and workspaces | Accounts, sign-in, workspaces, members, roles, grants, keys | [07](../design/07-identity-tenancy-and-security.md) |
| Solutions and drafts | Solutions, designs, drafts, versions, releases, the gallery | [02](../design/02-domain-and-data-design.md) |
| Canvas language | The document, node catalogue, references, expressions, validation | [03](../design/03-canvas-and-design-documents.md) |
| Compilers and publication | From a design to artefacts; the publication transaction | [04](../design/04-compilation-and-publishing.md) |
| Runtime pack and planes | Sources, node pack, catalogue resolvers; the interfaces to each component | [05](../design/05-runtime-integration.md) |
| Apps | Published endpoints, sessions, triggers, channels | [06](../design/06-apps-and-delivery.md) |
| API and web client | The HTTP API and the client's structure | [08](../design/08-api-and-web-client.md) |
| Operate | Runs, the inbox, usage, audit, health, evaluation | [09](../design/09-operations-testing-and-observability.md) |

## 5. From a drawing to a run

```mermaid
flowchart LR
    D[Draft\ncanvas document] --> V[Validate\nschema · references · policy]
    V --> R[Resolve\npin every reference to a version]
    R --> C[Compile\npure function per kind]
    C --> P[Publish\none transaction]
    P --> A[(Published artefacts\nimmutable)]
    A --> X1[Prism-Agents resolves\nan agent plan]
    A --> X2[Prism AI Workflow resolves\na flow plan]
    P --> X3[Prism-RAG stores\ntemplates and skills]
    L[App: live version] --> A
```

*Figure 3. The path of a design.*

| A design of kind | Compiles to | Read at run time by | Through |
|---|---|---|---|
| Agent | An **agent plan**: instructions, model target, parameters, tool and guardrail references, limits, context bindings, output schema, delegates and handoffs | Prism-Agents | `IAgentDefinitionSource`, implemented by the runtime pack, which builds an `AgentDefinition` with `AgentBuilder` |
| Team: supervisor or handoff | Agent plans, with `Delegates` or `Handoffs` on the leading agent | Prism-Agents | The same |
| Team: sequential, concurrent or group | A **flow plan** whose steps are agents | Prism AI Workflow | `IWorkflowDefinitionSource` |
| Flow | A **flow plan**: nodes, edges, variables, error policies, gates | Prism AI Workflow | `IWorkflowDefinitionSource`, implemented by the runtime pack, which builds a workflow definition from the plan with the node pack and Prism-Agents' agent node |
| Context layer | **Templates** of Prism-RAG (ingestion, extraction, compilation, retrieval) and the skills they name | Prism-RAG | Stored through its API at publication. Prism-RAG owns them from then on |
| What a workspace set up | Tenant settings: connections, routes, quotas; tool policy, MCP servers, sandbox limits | Prism Gateway, Prism-Agents | Their administration interfaces, when the setting changes. They are not part of a version |

Two properties follow.

- **A version is reproducible.** An artefact holds everything that decides behaviour, with every reference pinned. What it does not hold is a secret, which is a name, and a tenant setting, which belongs to the workspace and not to the version.
- **The design part can stop.** The runtime pack reads artefacts from the store, or over HTTP from a cache that never expires, because a version never changes.

## 6. With and without a context layer

| | Without Prism-RAG | With Prism-RAG |
|---|---|---|
| Installation | Studio, Prism-Agents, Prism AI Workflow, Prism Gateway, PostgreSQL | The same, and Prism-RAG in the same process or at an address |
| A solution can hold | Agents, teams, flows, apps | The same, and context layers |
| Palette | No knowledge, memory or retrieval nodes | All nodes |
| Catalogue | Models, tools, MCP servers, skills for agents, guardrails, sandboxes | The same, and skills for extraction |
| An agent's context | Its instructions, tools, and skills | The same, and passages, memory and citations |
| Screens | No Context area | Datasets, sources, templates, retrieval, graph, memories |
| Gallery | Templates that need no knowledge | All templates |

The context plane is one interface with one registration. When it is not registered, the catalogue has no context nodes, validation refuses a design that names one with the message that Prism-RAG is not installed, and the client hides the Context area. Nothing else asks.

A deployment can add Prism-RAG later. Existing solutions are unchanged, and the Context area appears.

## 7. Process view

### 7.1 Roles

Studio's host is one build with roles chosen by configuration, as Prism-RAG's host was.

| Role | Contains | Scales on |
|---|---|---|
| `design` | The design part and its API; serves the web client | People who build |
| `apps` | The apps part: chat and API endpoints, the event streams | Open conversations and requests |
| `runtime` | Prism-Agents and Prism AI Workflow with the runtime pack; Prism Gateway registered beside them | Runs |
| `context` | Prism-RAG's API and workers, when a deployment embeds it | Ingestion and retrieval load |
| `scheduler` | Schedules, retention, leased singletons | One active, by a lease |
| `channels` | Connections to messaging platforms | Channels |

### 7.2 Profiles

| | Minimal | Standard | Scale |
|---|---|---|---|
| For | Evaluation, small teams | Most production use | Many workspaces, heavy use |
| Processes | One container with every role | `design` and `apps` together, twice; `runtime` twice; `context` with its workers; sandbox executors | Each role on its own, on Kubernetes |
| Components | In process | In process within a role; `context` over HTTP | Prism Gateway's host as one point of egress; Prism-RAG as its own deployment |
| Database | PostgreSQL, one database, one schema for each component | The same, managed or highly available | The same, with a read replica |
| Sandbox | Off, or a local container engine | Container provider with a user-space kernel | Remote executor pool |

```mermaid
flowchart TB
    subgraph One["One container (Minimal)"]
        direction TB
        S[Studio: design · apps · scheduler · channels]
        R[Runtime pack]
        A[Prism-Agents]
        W[Prism AI Workflow]
        K[Prism-RAG · optional]
        G[Prism Gateway]
    end
    One --> PG[(PostgreSQL\nprism_studio · prism_agents · prism_workflow · prism_gateway · prism_rag)]
    G --> M[(Model endpoint)]
    One -.-> O[(OpenTelemetry collector · optional)]
```

*Figure 4. The Minimal profile. It replaces the profile in which Prism-RAG's host held every layer.*

## 8. Runtime views

### 8.1 Publishing an agent

```mermaid
sequenceDiagram
    autonumber
    participant B as Builder
    participant D as Design part
    participant P as Planes
    participant S as Store
    B->>D: Publish design (draft hash)
    D->>D: Validate document and references
    D->>P: Read workspace policy and catalogue (models, tools, sandbox)
    D->>D: Check the design against the policy
    D->>D: Resolve references to versions, compile to an agent plan
    D->>S: Insert version and artefact, outbox event (one transaction)
    D-->>B: Version n
    Note over D,S: Nothing is sent to Prism-Agents. It will ask for the plan when a run names it.
```

### 8.2 A turn of a chat app, with knowledge and one approval

```mermaid
sequenceDiagram
    autonumber
    participant U as End user
    participant AP as Apps part
    participant AG as Prism-Agents
    participant RP as Runtime pack
    participant WF as Prism AI Workflow
    participant GW as Prism Gateway
    participant RG as Prism-RAG
    U->>AP: Message to the app
    AP->>AP: Authorise, find the live version, open or continue the session
    AP->>AG: Start run (agent, version, session, user)
    AG->>RP: Find definition (name, version, tenant)
    RP-->>AG: AgentDefinition built from the agent plan
    AG->>WF: Run as a durable instance
    AG->>RG: Retrieve, as the user (context provider)
    AG->>GW: Model call, tagged with the run
    GW-->>AG: Tokens
    AG-->>AP: content.delta …
    AP-->>U: Stream
    AG->>WF: Tool call needs approval: raise it
    AG-->>AP: approval.requested, run.suspended
    Note over AG,WF: The run parks. No process is held.
    U->>AP: Approver decides in the inbox
    AP->>WF: Decision
    WF->>AG: Resume
    AG->>GW: Model call
    AG-->>AP: content.delta … run.completed, with sources
    AP->>RG: Attribute citations
    AP-->>U: Answer with citations
    AP->>AP: Store the transcript
```

Without a context layer, steps 7 and 19 do not happen and nothing else changes.

### 8.3 Publishing a context layer

```mermaid
sequenceDiagram
    autonumber
    participant B as Builder
    participant D as Design part
    participant RG as Prism-RAG
    participant S as Store
    B->>D: Publish context layer
    D->>D: Compile the canvas to templates
    D->>RG: Validate templates (dry run)
    RG-->>D: Valid, with identities
    D->>RG: Store skills, then templates, as published versions
    D->>RG: Pin the templates on the datasets
    D->>S: Insert version with the templates' identities
    D-->>B: Version n
    Note over D,RG: Prism-RAG owns the templates. A re-run of this publication stores nothing twice: a template's identity is its content.
```

## 9. Data ownership

| Record | Owner | Studio holds |
|---|---|---|
| Accounts, workspaces, members, grants, keys | Studio | The record |
| Drafts, versions, releases, published artefacts | Studio | The record |
| Catalogue entries: tool registrations, skills, prompts, sandbox profiles, guardrail choices | Studio | The record, and it projects them into tenant settings |
| Apps, sessions, transcripts, feedback, schedules, webhooks | Studio | The record |
| Model connections, routes, defaults, quotas, usage, cost | Prism Gateway | Nothing. It edits and reads through the model plane |
| Agent runs, steps, tool calls, the audit trail, tenant policy | Prism-Agents | A run's identifier on a session |
| Workflow instances, events, approvals, checkpoints | Prism AI Workflow | An instance's identifier on a run |
| Datasets, documents, chunks, templates, skills in use, artifacts, memories | Prism-RAG | A context layer's address and the identities of what it published |
| Secrets | The deployment's secret store | Names |

Studio stores a transcript of each conversation for display, with its citations. The history that a model reads is the session of Prism-Agents. The two are written from the same events and are not read from one another.

## 10. Identity and trust

```mermaid
flowchart LR
    subgraph Outside["Untrusted"]
        EU[End users]
        EXT[Systems calling webhooks and the API]
        CHN[Messaging platforms]
    end
    subgraph Edge["Studio: authentication boundary"]
        AU[Sign-in · keys · embed tokens · signatures]
    end
    subgraph Trusted["Inside the deployment"]
        ST[Studio parts]
        CMP[Components]
    end
    subgraph Isolated["Isolated"]
        SBX[Sandbox executors]
    end
    Outside --> AU --> ST
    ST -->|tenant + principal| CMP
    CMP --> SBX
    CMP --> MOD[(Model providers)]
    CMP --> SRC[(Sources, tools, MCP servers)]
```

*Figure 5. Trust boundaries.*

| Topic | Rule |
|---|---|
| Who authenticates | Studio, at its edge: a session of a signed-in person, an API key, an embed token, a webhook signature, a channel's verification |
| What a component sees | The workspace as the tenant and the person as the principal, in the claims the suite contract names. In one process it is the ambient principal. Over HTTP it is a short-lived token that Studio signs for that call's audience |
| Permissions | Studio's four roles map to the permissions each component already has. Studio never holds a permission a person lacks and uses it on their behalf, except for a published app that says anyone may use it: then the app's own identity is used, with the scope the app was published with |
| Knowledge as the user | A retrieval is made with the end user's token, so that Prism-RAG applies their access to documents. An app for anonymous users retrieves as the app |
| Secrets | Entered in Studio, written to the secret store, referred to by name from then on. The components read them through their own secret interfaces |
| Policy | Three levels that narrow: deployment configuration, workspace settings, design. Checked at publication and again, by the components, at run time |

## 11. Seams

| # | From and to | What crosses | Contract | Coupling |
|---|---|---|---|---|
| S11 | Studio to Prism Gateway | A workspace's settings and quotas; the catalogue of models; usage sums; a client for the playground | `IGatewayAdministration`, `IModelCatalogue`, `IUsageReader`, `IModelGateway`; or the management routes | Tight, or loose |
| S12 | Studio to Prism-Agents | Agent definitions, on request; a tenant's settings; runs, their events, pending inputs; the audit trail; a sandbox for trying code | `IAgentDefinitionSource` (implemented by Studio), `ITenantAdministration`, `IAgentRunner`, `IAuditWriter` and `IAuditReader`; or the server routes | Tight for definitions; loose possible for the rest |
| S13 | Studio to Prism AI Workflow | Workflow definitions, on request; node executors; instances, events, approvals and their decisions; erasure | `IWorkflowDefinitionSource` (implemented by Studio), the node interfaces, the instance and approval services; or the HTTP API | Tight for definitions and nodes; loose possible for the rest |
| S14 | Studio to Prism-RAG | Templates and skills, at publication; the catalogue of stages, functions and strategies; management of datasets and sources; retrieval tests; citation attribution | `PrismAI.RAG.Client` over the published API; or the contracts in process | Loose by default; optional |

Supplying a definition is tight by nature: the component calls an interface in its own process. That is why the runtime pack exists as a package apart from the design part. It is installed wherever agents and workflows run, and needs only the store of published artefacts.

## 12. Packages

| Package | Holds | May reference |
|---|---|---|
| `PrismAI.Studio.Abstractions` | The canvas document, artefact contracts, plane interfaces, extension points | `Microsoft.Extensions.AI.Abstractions` only |
| `PrismAI.Studio.Canvas` | The language: catalogue, references, expressions, validation, compilers. No I/O | Abstractions |
| `PrismAI.Studio` | The design part: its modules | Canvas, the planes |
| `PrismAI.Studio.Runtime` | The agent source, the workflow source, catalogue resolvers | Abstractions, `PrismAI.Agents`, `PrismAI.Workflow`, `PrismAI.Gateway.Abstractions` |
| `PrismAI.Studio.Nodes` | The node pack | Runtime, `PrismAI.Agents.PrismWorkflow` |
| `PrismAI.Studio.Nodes.Context` | The retrieval, answer and memory nodes | Nodes, `PrismAI.RAG.Client` |
| `PrismAI.Studio.Apps` | The apps part | Abstractions, the planes |
| `PrismAI.Studio.Channels.*` | One package for each messaging platform | Apps |
| `PrismAI.Studio.Planes.InProcess`, `.Http` | The two bindings of each plane | The components' packages, or their clients |
| `PrismAI.Studio.Planes.Context` | The context plane | `PrismAI.RAG.Client` |
| `PrismAI.Studio.Stores.PostgreSql` | The stores and migrations | — |
| `PrismAI.Studio.Server` | The routes | Studio, Apps |
| `PrismAI.Studio.WebUI` | The built web client | — |
| `PrismAI.Studio.Cli` | The tool `prism-studio` | The API's client |
| `PrismAI.Studio.Testing`, `.Conformance` | Fakes of the planes; kits for extensions | Abstractions |

The rule that makes a context layer optional is a rule of this table: only the three packages with `Context` in their name reference Prism-RAG, and no other package references them.

## 13. Technology

| Concern | Choice | Why |
|---|---|---|
| Platform | .NET 11, ASP.NET Core, minimal APIs | The suite's |
| Structure | A modular monolith: modules with internal code and a contracts project each | What the moved code is, and what its architecture tests hold |
| Store | PostgreSQL, schema `prism_studio`, row-level security, versioned SQL migrations | The suite contract |
| Client | React 19, TypeScript, Vite, Fluent UI 9, React Flow (`@xyflow/react`), TanStack Query, Zustand | The moved client. Prism Gateway's and Prism-Agents' consoles use React with TypeScript and Vite as well |
| Client to server | REST with an OpenAPI description, and server-sent events | The moved client, and the components' own streams |
| Background work | A queue and leases in PostgreSQL | No broker is needed |
| Expressions | References, templates with a closed list of filters, and rules built from a closed list of operators; evaluated in the node pack, validated in the canvas library | No code in a design |
| Telemetry | OpenTelemetry, with the suite's names | One trace across components |

## 14. Quality tactics

| Quality | Tactic |
|---|---|
| A design that works when published | Validation against live catalogues; a policy check at publication; a test run that uses the real components; evaluation sets as a gate |
| No lost work | Drafts saved on change with a content hash; the client keeps what the server did not acknowledge |
| Run-time independence | Immutable artefacts; sources that answer from the store; apps that need only the store and the components |
| Isolation | The tenant on every plane call; row-level security; no cross-workspace query in any module |
| Evolvability | A schema version on the canvas document and on each artefact; an artefact is rebuilt by its own version's builder, so an old version keeps running after an upgrade |
| Performance of the editor | Only the visible part of a canvas is rendered; validation is incremental in the client and whole on the server |
| Operability | One console; one health page over every component; the suite's telemetry names |

## 15. Risks

| Risk | Why it matters | Mitigation |
|---|---|---|
| The components' interfaces move | Studio references four components, each still before its release 1.0 | Every use is behind a plane or a source. The shared probe of the release train compiles Studio's uses |
| A gap in a component blocks a feature | Section 7.17 of the requirements lists thirteen | Each has an interim measure, marked in code, and an owner |
| Flow plans built in code drift from what Prism AI Workflow's documents can express | Two ways to define a workflow | The plan is the only form at run time. Export to a document is a convenience, and says what it cannot express |
| The moved code brings Prism-RAG's assumptions with it | It called a model resolver, a run service and a workspace context that no longer exist | Design 11 maps each to its replacement, and the moved suites are the acceptance test |
| Studio becomes the place where everything is added | The top layer is the easiest place to put a feature | Principle 1, and the architecture test of STU-PLT-1 |
| A second transcript | Studio's and the agent session's could disagree | Both are written from one event stream. Only Studio's is shown; only the session's is read by a model |

## 16. Sources

- [System requirements](../product/requirements/system-requirements.md) of this product.
- [Suite architecture](../../architecture/prism-suite-architecture.md), draft 0.4, and the [simplification plan](../../design-changes/prism-suite-simplification-plan.md), draft 0.4.
- [Changes to Prism-RAG](../../design-changes/prism-rag-changes.md), draft 0.3.
- Prism-RAG: [architecture overview](../../../products/Prism-RAG/docs/design/01-architecture-overview.md), [AI runtime](../../../products/Prism-RAG/docs/design/04-ai-runtime-agent-framework.md), [front end](../../../products/Prism-RAG/docs/design/08-frontend-design.md).
- Prism-Agents: [architecture](../../Prism-Agents/architecture/prism-agents-architecture.md) and [requirements](../../Prism-Agents/product/requirements/system-requirements.md).
- Prism Gateway: [architecture](../../Prism-Gateway/architecture/prism-gateway-architecture.md).
- Prism AI Workflow: [README](../../../products/Prism-Workflow/README.md) and [wiki](../../../products/Prism-Workflow/docs/wiki.md).
