# 05 — Runtime Integration

How the components get what Studio published, and how Studio reaches each component. Two mechanisms carry everything: **sources**, through which a component asks the runtime pack for a definition, and **planes**, through which Studio's parts call a component.

## 1. The runtime pack

`Prism.Studio.Runtime` and `Prism.Studio.Nodes` are installed in the process that runs Prism-Agents and Prism AI Workflow. One call registers them.

```csharp
services.AddPrismStudioRuntime(options =>
{
    options.UsePostgreSqlArtefacts();        // or UseHttpArtefacts(designAddress)
    options.AddNodePack();                   // Prism.Studio.Nodes
    options.AddContextNodes();               // Prism.Studio.Nodes.Context, when Prism-RAG is present
});
```

It registers an `IAgentDefinitionSource` with Prism-Agents, an `IWorkflowDefinitionSource` with Prism AI Workflow (through `AddWorkflowSource<T>()`), and the resolvers of section 4. [L05](../low-level-design/L05-runtime-pack.md) specifies each class.

### 1.1 Reading artefacts

```csharp
public interface IPublishedArtifactReader
{
    ValueTask<PublishedArtefact?> FindAsync(WorkspaceId workspace, ArtefactRef reference, CancellationToken ct);
    ValueTask<PublishedArtefact?> FindOnlyVersionAsync(WorkspaceId workspace, string pinnedName, CancellationToken ct);
    ValueTask<Stream?> OpenBlobAsync(WorkspaceId workspace, string hash, CancellationToken ct);  // skill files
}
```

| Implementation | Reads | For |
|---|---|---|
| `PostgreSqlArtifactReader` | `prism_studio.published_artefacts` and `blobs`, under the tenant's row-level security | A runtime host that shares the database, which every profile's does |
| `HttpArtifactReader` | `GET /api/v1/runtime/artefacts/{kind}/{name}/{version}` on the design part, with a service credential | A runtime host that is given no access to Studio's schema |

Both keep what they read in a bounded cache in the process, with no expiry: a version never changes. A test artefact is cached until its expiry time.

`FindAsync` answers null for a version that does not exist, and throws a transient exception when the store cannot be reached. The two components treat null as "unknown" and an exception as "try later", which is the contract of both source interfaces.

### 1.2 The agent source

```csharp
internal sealed class StudioAgentSource(IPublishedArtifactReader artefacts, AgentPlanBuilders builders) : IAgentDefinitionSource
{
    // Prism-Agents calls this from IAgentCatalog.FindAsync(name, version, tenant, ct), after its start-up registrations.
    public async ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct) { … }
}
```

| Step | Does |
|---|---|
| 1 | Without a version, answers null. Studio always starts a run with a version, so a run can never drift to "the latest" |
| 2 | Reads the artefact of kind `agent`. Null when there is none |
| 3 | Picks the builder for the plan's schema version, and builds an `AgentDefinition` with Prism-Agents' `AgentBuilder` (section 1.3) |
| 4 | Sets the definition's version to the artefact's version with `WithVersion`. Prism-Agents also hashes the built definition and records it under that version; two builds of one plan must therefore be equal, and a test holds that they are |
| 5 | Caches the built definition by tenant, name and version |

### 1.3 From an agent plan to a definition

| In the plan | Built with | Note |
|---|---|---|
| `instructions` | `AgentBuilder` instructions, with the template's variables bound from the run's input at the start of each run | The moved template renderer |
| `model.target`, `fallbacks`, `parameters` | `ModelTarget.Route`, `.Default` or `.Model(ModelRef.Parse(…))`; `FallbackModels`; `ModelParameters` | Prism-Agents asks Prism Gateway at each step |
| `limits` | `RunLimits` | Prism-Agents caps them at the tenant's ceiling |
| `tools[]` | `ToolBinding` = an `AIFunction` from the tool's source (section 4.1) and a `ToolDescriptor` from the plan's copy | The risk class is the plan's, never recomputed |
| `tools[].approval` | `ApprovalPolicy` | `always` adds the tool to those that need approval |
| `mcp[]` | `McpToolProvider.CreateAsync(registration, pool, tenant, ct)`, restricted to the listed tools, with the pinned hash | The registration is the tenant's, read from Prism-Agents' tenant settings |
| `context[]` of kind `knowledge` and `memory` | `UsePrismRag(r => r.Retrieve(…).WithRetrievalTools(…).WithMemory(name))` of `PrismAI.Agents.PrismRag` | Only when the context nodes are registered. Otherwise the build fails with `studio.context.unavailable`, which validation prevents |
| `skills[]` | The framework's skills provider over `StudioSkillsSource`, attached as a context provider | Section 4.3 |
| `guardrails[]` | `GuardrailSet`, from the guardrail catalogue (section 4.2) | — |
| `sandbox` | `SandboxPolicy`; and the code tool when `codeExecution` is set | Prism-Agents narrows it by the tenant's sandbox settings |
| `output` | `WithOutput(name, schema, mode)` | — |
| `delegates[]`, `handoffs[]` | `DelegateTo(new DelegateBinding { Agent, Description, Risk, PassConversation, FailureEndsRun })`, `HandOffTo(…)`, `HandoffHistory` | The risk and the description are set explicitly (STU-DEP-6). A delegate is found through this same source when it runs |
| `compaction` | `ContextOptions` | — |

### 1.4 The workflow source

```csharp
internal sealed class StudioWorkflowSource(IPublishedArtifactReader artefacts, FlowPlanBuilders builders) : IWorkflowDefinitionSource
{
    public async ValueTask<ResolvedWorkflow?> FindAsync(WorkflowLookup lookup, CancellationToken ct) { … }
    // WorkflowLookup(Name, Version, TenantId) → ResolvedWorkflow(IWorkflowDefinition) { TenantId }
}
```

It reads the artefact of kind `workflow` and answers with an `IWorkflowDefinition<JsonElement, JsonElement>` whose `BuildAsync` returns the Agent Framework workflow that the moved compiler wires from the flow plan, with each node attached to the host through `WorkflowBuildContext`. Prism-RAG's own host plugin for Prism AI Workflow runs a compiled canvas this way today. The definition is built in code and not written as a workflow document, and the reason is in ADR-S04: the document format has no iteration, no workflow as a step and no agent node, and a compiled definition has all three.

| In the plan | Built with |
|---|---|
| A node | `context.Node(…)` with the executor its node type creates. A node that must never wait for an approval is built with `UngatedNode` |
| An `agent` node | Prism-Agents' `context.AgentNode<TContext,TOut>(name, agent, input, output, agentVersion)` and `builder.AddAgentNode(node)`. The agent is resolved by name and version through the agent source. Each activation is a governed run in the instance's tenant |
| An `approval` node | A node with a gate: `mode` `requireApproval`, `assignTo`, `requireApprovers`, `expiresAfter`, `onExpiry`, `onRejection` |
| An `await-response` node | A node that raises a request and parks. The answer arrives through the instance's requests |
| An edge | An edge that carries `NodeActivation(FromNodeId, Port, Step)`, as the moved compiler builds them |
| `loop`, `iteration`, `parallel` | The sub-graphs the moved compiler builds for them, with a step counter and the container's bound |
| `delay`, `wait-event` | Prism AI Workflow's own timer and event wait, where it ships a timer service; until then Studio's scheduler resumes the instance (STU-DEP-1) |
| `subflow` | A node that starts the other flow as a child instance and waits for its result |
| Variables | Workflow state, under the keys the moved compiler uses. A checkpoint holds them |
| Limits | A step counter and a deadline in the state, checked at every activation; the cost limit reads the run's usage from the model plane |

The builder is the back half of Prism-RAG's `CanvasCompiler`, which built an Agent Framework workflow from a canvas document. Its front half, which read the draft, is now the compiler of [document 04](04-compilation-and-publishing.md), and between the two is the flow plan.

## 2. The node pack

```csharp
public interface IWorkflowNodeFactory                 // moved from PrismRag.Abstractions.Agents
{
    NodeDescriptor Descriptor { get; }
    ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph);
    ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context);
}

public abstract class NodeExecutor : Executor<NodeActivation>     // moved from PrismRag.AI.Canvas
{
    protected abstract ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken);
    protected internal virtual ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken);
}
```

| Topic | Design |
|---|---|
| The base | `NodeExecutor`, moved from `PrismRag.AI/Canvas`: resolves references, applies the error policy, counts the step, emits `node.started` and `node.completed`, and writes outputs to state |
| What a node may use | The services its `NodeExecution` gives it: the model plane for a `model` or `categorize` node; a tool by reference; the sandbox for `code`; the guarded HTTP client for `http-request`; the context client for the context nodes |
| What a node may not do | Call a provider, keep state outside the workflow state, or block on a person. Waiting is a gate or a request |
| Large values | Travel as handles to blobs. A checkpoint never holds a document's body |
| Idempotency | A node with an effect derives a key from the run, the node, the step and the call (`IdempotencyKeys.For`), records it in the effect ledger before the effect, and passes it on. A replayed superstep then repeats no effect |
| Events | The node's events go to the instance's event stream, from where the apps part projects them ([document 06](06-apps-and-delivery.md)) |
| Extension | A package adds `IWorkflowNodeFactory` types. The kit `TCK-NODE` holds: the descriptor's schema accepts the fixture configuration; outputs match the declared schema; a replay repeats no effect; the node honours cancellation within two seconds |

## 3. Planes

A plane is Studio's interface to one component, in `Prism.Studio.Abstractions`. The modules reference planes and nothing of a component.

| Plane | In process, over | Over HTTP, over |
|---|---|---|
| `IModelPlane` | `IGatewayAdministration`, `IModelCatalogue`, `IUsageReader`, `IModelGateway` | The gateway's `/manage` routes and `/v1` routes |
| `IAgentPlane` | `ITenantAdministration`, `IAgentRunner` and `IRunHost`, `IAuditWriter`, `IAuditReader`, `ISandboxProvider` | The routes of `PrismAI.Agents.Server` |
| `IRunPlane` | The instance, approval and erasure services of Prism AI Workflow | Its HTTP API |
| `IContextPlane` | Prism-RAG's contracts | `PrismAI.RAG.Client` |

Every member takes the workspace as its first argument. A binding never reads it from anywhere else.

### 3.1 The model plane

| Member | Does | Component operation |
|---|---|---|
| `GetSettingsAsync`, `UpdateSettingsAsync(expectedVersion)` | A workspace's connections, permitted models, routes, defaults and rate limits, as one versioned document | `IGatewayAdministration`, with `TenantModelSettings` |
| `CheckConnectionAsync` | Tests a connection | The same |
| `GetQuotasAsync`, `UpdateQuotasAsync` | Token and cost quotas | The same |
| `ListModelsAsync`, `DescribeAsync`, `EstimateCostAsync` | The models a workspace can use, their capabilities and prices | `IModelCatalogue` |
| `SumUsageAsync`, `QueryUsageAsync` | Usage and cost by day, model, feature, user, session, run, agent | `IUsageReader` |
| `OpenPlaygroundClientAsync` | A chat client for the playground, with the use `studio.playground` | `IModelGateway.GetChatClientAsync` |
| `DeleteTenantAsync`, `ExportTenantAsync` | Offboarding | `IGatewayAdministration` |

The gateway has no operation that changes one connection or one route: the whole settings document is written, with the version that was read. The Catalogue module therefore edits a copy, and on `409` reads again and applies the edit to the newer document.

### 3.2 The agent plane

| Member | Does | Component operation |
|---|---|---|
| `EnsureTenantAsync`, `SuspendAsync`, `DeleteTenantAsync`, `ExportTenantAsync` | A tenant's life | `ITenantAdministration`; `/admin/tenants…` |
| `GetTenantSettingsAsync`, `UpdateTenantSettingsAsync` | Tool policy, MCP servers, sandbox limits, the Prism-RAG binding, content capture, retention | `TenantSettings` |
| `StartRunAsync`, `GetRunAsync`, `ReadEventsAsync`, `GetPendingAsync`, `AnswerAsync`, `CancelAsync`, `SuspendAsync`, `ResumeAsync` | Runs of agents | `IAgentRunner.StartAsync` and the `RunHandle` it returns; `IRunHost`; `/agents/{agent}/runs`, `/runs/{id}/…` |
| `ListApprovalsAsync`, `DecideAsync` | Approvals of tool calls | `/approvals`, `/runs/{id}/approvals/{requestId}` |
| `WriteAuditAsync`, `QueryAuditAsync`, `ExportAuditAsync`, `VerifyAuditAsync` | The one audit trail | `IAuditWriter`, `IAuditReader` |
| `DeleteSessionAsync`, `DeleteUserDataAsync` | Erasure on request | `/sessions/{id}`, `/users/{id}/data` |
| `ProbeSandboxAsync`, `OpenSandboxSessionAsync` | A sandbox profile's isolation, and a session to try code in | `ISandboxProvider` |

Prism-Agents has no route that takes audit records. In process, Studio writes through `IAuditWriter`. A design part that runs apart from the runtime writes its audit records to its outbox, and the runtime host's pack delivers them to the writer, in order, for each workspace.

### 3.3 The run plane

| Member | Does | Component operation |
|---|---|---|
| `StartAsync` | Starts an instance of a named workflow and version, with an idempotency key | `POST /workflows/{name}/instances?version=` |
| `GetAsync`, `ListAsync`, `GetGraphAsync`, `GetStateAsync` | Reads instances | `GET /instances…` |
| `StreamEventsAsync`, `GetHistoryAsync` | The event stream, resumable | `GET /instances/{id}/events`, `/events/history` |
| `CancelAsync`, `SuspendAsync`, `ResumeAsync`, `RerunAsync`, `RetryAsync` | Control | `POST /instances/{id}/…` |
| `ListRequestsAsync`, `RespondAsync` | Questions an instance asked | `/instances/{id}/requests…` |
| `ListApprovalsAsync`, `DecideAsync` | The approval queue | `/approvals…` |
| `PublishEventAsync` | A domain event, for `wait-event` and event apps | `POST /events` |
| `EraseInstanceAsync`, `EraseTenantAsync` | Erasure | `IInstanceEraser` |

### 3.4 The context plane

It has two halves.

| Half | Members | Used by |
|---|---|---|
| What Studio itself needs | `GetCatalogueAsync`, `ValidateTemplatesAsync`, `TestTemplateAsync`, `PublishTemplatesAsync`, `PublishSkillAsync`, `PinTemplatesAsync`, `AttributeCitationsAsync`, `EnsureTenantAsync`, `EraseTenantAsync`, `ForgetUserAsync`, `GetHealthAsync` | Catalogue, Publishing, Apps, Workspaces |
| Forwarding | `ForwardAsync(request)` | The Context area of the client |

The knowledge screens (datasets, files, documents, chunks, sources, artifacts, the graph, memories, retrieval tests) are Prism-RAG's own API, forwarded. Studio does not model those resources a second time: the route `/api/v1/context/{binding}/{**path}` authenticates the person, checks that the binding belongs to their workspace, replaces the credential with a token for Prism-RAG that carries the same workspace and principal, and forwards the request and its stream. The client's types for those routes are generated from Prism-RAG's OpenAPI description.

When the plane is not registered, `IContextPlane` resolves to a null object whose every member fails with `studio.context.not_installed`, and whose `IsAvailable` is false. The catalogue, the validator and the client read `IsAvailable`; nothing else needs to.

## 4. Catalogue resolvers

They turn a reference in a plan into what Prism-Agents needs. They are in the runtime pack, because they run where the agent runs.

### 4.1 Tools

```csharp
public interface IToolSource
{
    string Kind { get; }       // "builtin", "http", "openapi", "context", or an extension's
    ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct);
}
```

| Kind | The function it creates |
|---|---|
| `builtin` | A tool of `PrismAI.Agents.Tools` (`http_fetch`, `file_read`, `file_write`, `file_list`), or one the moved tool plugins provide: email, web search, web page, scholarly search, read-only SQL |
| `http` | One HTTP request from the plan's description, with the model's arguments bound to its parameters, through the guarded client, with the named credential read from the secret store at call time |
| `openapi` | One operation of an OpenAPI description, built as `http` is |
| `context` | A retrieval tool of `PrismAI.Agents.PrismRag` |
| MCP | Not a tool source: Prism-Agents' own MCP client creates those |

A tool's descriptor comes from the plan. A source creates only the function, so a source cannot change a published risk class.

### 4.2 Guardrails

```csharp
public interface IGuardrailFactory
{
    string Id { get; }                               // "pii.mask"
    JsonNode SettingsSchema { get; }
    GuardrailStages Stages { get; }                  // Input, ToolCall, Output
    object Create(JsonNode settings);                // an IInputGuardrail, IToolCallGuardrail or IOutputGuardrail of Prism-Agents
}
```

Prism-Agents has the guardrail interfaces and no guardrails. Until it ships a library (STU-DEP-7), the runtime pack has a small one behind those interfaces:

| Id | Stage | Does |
|---|---|---|
| `pii.mask` | Input, output | Masks or blocks patterns: email, phone, card and national numbers, by the moved pattern redaction |
| `pattern.block` | Any | Blocks on a list of patterns |
| `topic.allow` | Input | A model classifies the request against a list of allowed topics, and blocks or escalates the rest |
| `injection.detect` | Input, tool call | A model, and rules, look for an instruction that came in as content |
| `output.schema` | Output | Blocks an answer that does not match the agent's declared structure |
| `length.limit` | Input, output | Bounds on size |

A guardrail that calls a model gets it from Prism Gateway through the run's context, with the use `agents.guardrail.<id>`, so that its cost is in the ledger under the run.

### 4.3 Skills

`StudioSkillsSource` gives the framework's skills provider the skills a plan names: each skill's name and description at once, and its instructions and files, from `IPublishedArtifactReader.OpenBlobAsync`, when the model loads it. It is the moved `FileManagerSkillsSource`, reading pinned versions from Studio's store in place of folders of Prism-RAG's file manager.

A skill's script runs only in the agent's sandbox, as a call that needs approval. An agent with a skill that has scripts and no sandbox cannot be published.

Prism-Agents does not have skills in its definition (STU-DEP-8). When it does, the skills of a plan map to it, and this source is what it is given.

## 5. Projecting the catalogue into tenant settings

Some of what a workspace sets up is not part of any version: it is a setting of the tenant in a component. The Catalogue module projects it.

| In Studio | Projected to | When |
|---|---|---|
| The workspace's policy on tools: allowed tools, highest risk, hosts for `http_fetch` | `TenantSettings.Tools` (`ToolPolicy`) of Prism-Agents | On change |
| `mcp_servers` | `ToolPolicy.McpServers` as `TenantMcpServer` entries | On change |
| The sandbox profiles' widest limits, and the least isolation | `TenantSettings.Sandbox` | On change |
| A context binding | `TenantSettings.PrismRag`: endpoint, workspace, credential name | On change |
| The approval rules of the workspace | The tenant's approval policy in Prism-Agents, and gate overrides in Prism AI Workflow | On change |
| Retention | Each component's own retention setting | On change |
| Model connections, routes, defaults, quotas | Not projected: they are edited in place, in the gateway | — |

A projection is a row of `workspace_provisioning` for each component: the version of Studio's settings that was last applied, and the last error. It is applied in the request that changed the setting, and retried by a leased job when the component could not be reached. Until it succeeds the screen says that the setting has not taken effect.

Prism-Agents lets a tenant's settings only narrow the deployment's, so a projection that asks for more than the deployment allows is refused there. Studio checks against `Prism:Studio:Policy` first, so that the refusal is rare and is explained when it happens.

## 6. Creating and removing a workspace

| Step | Create | Remove |
|---|---|---|
| Studio | Insert the workspace and its owner | Mark as being deleted; stop its apps and triggers |
| Prism Gateway | Write empty settings that permit the deployment's default connections | `DeleteTenantAsync` |
| Prism AI Workflow | Nothing: a tenant exists when it is first used | `EraseTenantAsync`, after running instances were cancelled |
| Prism-Agents | `EnsureTenantAsync`, then the first projection | Its tenant deletion |
| Prism-RAG, for each binding | `EnsureTenantAsync` with the workspace's limits | `EraseTenantAsync` |
| Studio | Mark as active | Delete its rows; write the closing audit record |

Each step is idempotent and recorded, so that the operation resumes where it stopped. A workspace is usable when Studio, the gateway and Prism-Agents have succeeded. A failed context binding leaves the workspace active with that binding marked as not ready.

## 7. Interim measures

Each is marked in code with the condition's identifier, and removed when the component closes it.

| Condition | Measure | Where |
|---|---|---|
| STU-DEP-1, STU-DEP-2 | Schedules and delays are due times in Studio's tables, fired by a leased scheduler | Apps; the `delay` node |
| STU-DEP-3 | The document-format routes of Prism AI Workflow are not mapped by Studio's host | Host |
| STU-DEP-4, STU-DEP-10 | Flow plans are built through the compiled interface | `StudioWorkflowSource` |
| STU-DEP-5 | An agent's version is a hash of the workspace and the plan | Publishing |
| STU-DEP-6 | A delegate's risk and description are in the plan. A delegate and a handoff target are stored again under a pinned name, since a binding carries no version | Compiler; runtime |
| STU-DEP-7 | The guardrail pack of section 4.2 | Runtime |
| STU-DEP-8 | Skills as a context provider | Runtime |
| STU-DEP-11 | Studio's host registers the gateway's tenant resolver over `tenant_id` | Host |
| STU-DEP-12 | Prices are read-only in Studio | Catalogue |
