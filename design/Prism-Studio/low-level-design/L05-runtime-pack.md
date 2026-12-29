# L05 — Runtime Pack

The packages `Prism.Studio.Runtime`, `Prism.Studio.Nodes` and `Prism.Studio.Nodes.Context`: what is loaded into the process that runs Prism-Agents and Prism AI Workflow, and turns a published plan into something those two execute. The pack references no module of Studio.

## 1. Registration

```csharp
public static IServiceCollection AddPrismStudioRuntime(this IServiceCollection services, Action<StudioRuntimeBuilder> configure);

public sealed class StudioRuntimeBuilder
{
    public StudioRuntimeBuilder UsePostgreSqlArtefacts(Action<PostgreSqlArtefactOptions>? configure = null);
    public StudioRuntimeBuilder UseHttpArtefacts(Uri designPart, Action<HttpArtefactOptions>? configure = null);
    public StudioRuntimeBuilder AddNodePack();                    // Prism.Studio.Nodes
    public StudioRuntimeBuilder AddContextNodes();                // Prism.Studio.Nodes.Context; needs PrismAI.RAG.Client and PrismAI.Agents.PrismRag
    public StudioRuntimeBuilder AddPlugin(IStudioPlugin plugin);  // nodes, tool sources, guardrails of an extension
}
```

| Service | Lifetime | Registered as |
|---|---|---|
| `StudioAgentSource` | Singleton | `Prism.Agents.IAgentDefinitionSource` |
| `StudioWorkflowSource` | Singleton | `Prism.Workflows.Abstractions.IWorkflowDefinitionSource`, through `AddWorkflowSource<StudioWorkflowSource>()` |
| `IPublishedArtifactReader` | Singleton | The chosen reader, wrapped in `CachingArtifactReader` |
| `NodeCatalogue` | Singleton | Built from every `IWorkflowNodeFactory` and `IContainerNodeCompiler` |
| `ToolSourceRegistry`, `GuardrailRegistry` | Singleton | By `Kind` and by `Id` |
| `IAgentPlanContributor` (0 to many) | Singleton | Each adds to an `AgentBuilder` what its package knows about |
| `IRunEffectLedger` | Singleton | `PostgreSqlRunEffectLedger` |
| `IEnvironmentVariableSource` | Singleton | `SecretBackedEnvironmentSource` |

Start-up validation fails the host, with the name of what is missing, when: no reader is chosen; the node pack is not added; two factories claim one type and version; `AddContextNodes` was called and no `PrismAI.RAG.Client` is registered.

## 2. Reading artefacts

```csharp
internal sealed class PostgreSqlArtifactReader(NpgsqlDataSource data) : IPublishedArtifactReader
{
    // SET LOCAL prism.tenant_id = @w;
    // SELECT schema, content, content_hash, design_version_id, test_expires_at
    //   FROM prism_studio.published_artefacts
    //  WHERE workspace_id = @w AND kind = @k AND name = @n AND version = @v;
}

internal sealed class HttpArtifactReader(HttpClient http, IServiceTokenSource tokens) : IPublishedArtifactReader
{
    // GET {design}/api/v1/runtime/artefacts/{workspace}/{kind}/{name}/{version}
    // 200: the bytes, with X-Content-Hash and X-Schema; 404: null; anything else: transient
    // The bytes are hashed and compared with X-Content-Hash before they are returned.
}
```

**The unversioned lookup.** `IAgentDefinitionSource.FindAsync` may be called with a null version: Prism-Agents does so for a delegate and for a handoff target, whose bindings carry a name and no version. The readers therefore offer one more query, used only for pinned names (section 3.3):

```sql
SELECT version, schema, content, content_hash FROM prism_studio.published_artefacts
 WHERE workspace_id = @w AND kind = 'agent' AND name = @n
 FETCH FIRST 2 ROWS ONLY;                                         -- exactly one row is the answer; two is a defect and answers null
```

`CachingArtifactReader`:

| Topic | Design |
|---|---|
| Key | Workspace, kind, name, version |
| Entries | The artefact, and separately the agent definition built from it (section 3). A flow's workflow is not kept: it is built for each instance (section 4), and what is kept once per artefact is its read plan, in `FlowPlanCache` |
| Bound | 256 MB of artefact bytes and 2,000 built definitions by default (`Prism:Studio:Artefacts:Cache`), least recently used out first |
| Expiry | None for a published artefact: it never changes. A test artefact's entry leaves at its `ExpiresAt` |
| A miss | One flight for each key: concurrent callers wait for the first read |
| A not-found | Cached for 5 seconds only, so that a version published a moment ago is found |
| Failure | Not cached. The reader throws `ArtefactStoreUnavailableException`, which both sources let through: Prism-Agents and Prism AI Workflow treat an exception from a source as "try later" and a null as "unknown" |

## 3. The agent source

```csharp
internal sealed class StudioAgentSource(IPublishedArtifactReader artefacts, AgentPlanBuilders builders, BuiltDefinitionCache cache) : IAgentDefinitionSource
{
    public async ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct)
    {
        if (!WorkspaceIds.TryParse(tenant, out var workspace)) return null;            // not a Studio tenant
        var artefact = version is null
            ? (ArtefactNames.IsPinned(name) ? await artefacts.FindOnlyVersionAsync(workspace, name, ct) : null)
            : await artefacts.FindAsync(workspace, new ArtefactRef(ArtefactKind.Agent, name, version), ct);
        if (artefact is null) return null;
        return await cache.GetOrBuildAsync(artefact, () => builders.For(artefact.Schema).BuildAsync(artefact, workspace, ct));
    }
}
```

A name with no version that is not a pinned name answers null. Studio always starts a run with a version, so nothing of Studio's can drift to "the latest".

### 3.1 The builder for `prism.studio/agent/1`

```csharp
public sealed class AgentPlanBuilderV1(IEnumerable<IAgentPlanContributor> contributors, ToolSourceRegistry? tools = null, ISecretReader? secrets = null,
                                       IInstructionValues? values = null, IServiceProvider? services = null, GuardrailRegistry? guardrails = null) : IAgentPlanBuilder
{
    public string Schema => AgentPlan.Schema;
    public async ValueTask<AgentDefinition> BuildAsync(PublishedArtefact artefact, CancellationToken ct);     // the workspace is the artefact's
}
```

| Plan | Call on `Prism.Agents.AgentBuilder` | Note |
|---|---|---|
| `name` | `new AgentBuilder(plan.Name)` | — |
| The artefact's version | `WithVersion(artefact.Ref.Version)` | Prism-Agents records its own hash of the definition under this version |
| `description` | `WithDescription` | — |
| `instructions` | `WithInstructions` | The template text, with its `sys`, `conv` and plain `env` references left in place. When it has references, `InstructionsContextProvider` (key `studio.instructions`, asked at each step, a failure ignored) supplies their values. Prism-Agents gives a provider's output to the model as data after the history, never as instructions (its SEC-3), so the provider cannot replace the instructions: it sends the values as one message, `{{reference}} = value` for each. The values come from an `IInstructionValues`; the default gives `sys.query`, the user's last message |
| `model.target` | `UseRoute(name)` for `route:<name>`; `UseModel(ModelTarget.Default(kind))` for `default:<kind>`; `UseModel(text)` for `connection/model` | — |
| `model.fallbacks` | `WithFallback(params string[])` | — |
| `model.parameters` | `WithParameters(p => p with { … })` | Only the values the plan sets. Presence and frequency penalties, which Prism-Agents' parameters lack, travel in `Additional` under the names `ChatOptions` gives them |
| `limits` | `WithLimits(l => l with { MaxSteps, MaxTokens, MaxCost, MaxActiveTime, MaxDepth, MaxAgents })` | Prism-Agents caps them at the tenant's ceiling |
| `tools[]` | `AddTools(new PlannedToolProvider(workspace, tools, secrets))` | Section 7. One tool provider for the agent, not one `AddTool` each: it describes every tool with the plan's descriptor (timeout, result limit, overflow as Prism-Agents' `Truncate` or `Store`, parallel safety, credential kinds) and makes each `PlannedFunction` for each run through its source, with the run's `ToolActivation` (which carries the agent), since the built-in tools need Prism-Agents' per-run services. A source the runtime lacks fails the build with `studio.runtime.unknown_tool_source` |
| `tools[].approval == Always` | `RequireApproval(rule => rule.ForTool(names).AssignTo("group:studio-deciders"))` | Beyond what the tenant's policy asks for the tool's risk. Prism-Agents refuses a rule without approvers and a plan names none, so the rule is assigned to the workspace's deciders, a group the component caller gives every principal that holds `approvals.decide` (L06, section 2.1) |
| `mcp[]` | `AddTools(provider, tools)` with a provider from `McpToolProvider.CreateAsync(registration, pool, tenant, ct)` | The registration is the tenant's `TenantMcpServer` of that name. If its current tool list's hash is not `pinnedToolsHash`, Prism-Agents withholds the tools, which is the intended behaviour |
| `context[]` | Not handled here | A contributor of `Prism.Studio.Nodes.Context` handles it (section 3.2). With no contributor, the build fails with `studio.context.unavailable` |
| `skills[]` | `var skills = StudioSkills.ProviderFor(workspace, plan.Skills, plan.Sandbox, blobs, time)`; `AddContextProvider(skills, { Key, Cadence = Run, OnFailure = Continue })`; `AddTools(skills.Tools)` | Section 8. Without a reader of published artefacts the build fails with `studio.runtime.skills_unavailable` |
| `guardrails[]` | `AddGuardrail(IInputGuardrail)`, `AddGuardrail(IToolCallGuardrail, escalateTo)`, `AddGuardrail(IOutputGuardrail)` | Section 8. An `escalate` finding of a tool-call guardrail goes to the approvers the plan names, or to `group:studio-deciders` when it names none |
| `outputRelease` | `ReleaseOutput(OutputRelease.Streaming or AfterGuardrails)` | The compiler sets `AfterGuardrails` when an output guardrail may change or block |
| `sandbox` | `WithSandbox(new SandboxPolicy { … })`; and the code tool of Prism-Agents when `codeExecution` | — |
| `output` | `WithOutput(name, schema, mode)` for `schema` | `schemaMode` takes Prism-Agents' output modes, `Native` or `Validated` |
| `delegates[]` | `DelegateTo(new DelegateBinding { Agent = d.Agent, Description, Risk, PassConversation, FailureEndsRun, MaxResultBytes })` | `d.Agent` is a pinned name (section 3.3) |
| `handoffs[]` | `HandOffTo(names)`, `WithHandoffHistory` | Pinned names. A handoff's description is the target's own, which the target's definition carries. `handoffHistory` is the rule of the agent whose plan it is: Prism-Agents applies it to the agent that reads the stored conversation, so the target sees only the user's message on the turn of the handoff, and on the session's next turn the agent the request names reads the history under its own rule (`DropHandoffCalls` hides the handoff call, `KeepAll` keeps it) |
| `compaction` | `WithContextStrategy(IChatReducer)` | Prism-Agents' context strategies: `none`; `drop-oldest` and `sliding-window` keep `keepTurns`; `summarise` keeps `keepTurns` and summarises the rest; `automatic`. A summary is written by the agent's own model target; any other strategy fails the build with `studio.runtime.unsupported_part` |

The build is deterministic: two builds of one artefact give definitions that Prism-Agents hashes alike. What could break that is ordering and object identity, so every list is added in the plan's order, which the compiler sorted, and no value of the build comes from the clock, the machine or the request.

### 3.2 Contributors

```csharp
public interface IAgentPlanContributor
{
    bool Handles(AgentPlan plan);
    ValueTask ApplyAsync(AgentPlan plan, AgentBuilder builder, AgentBuildContext context, CancellationToken ct);
}
```

`PrismRagPlanContributor`, in `Prism.Studio.Nodes.Context`, handles `context[]`:

```csharp
builder.UsePrismRag(rag =>                                         // extension of PrismAI.Agents.PrismRag
{
    foreach (var k in plan.Context.Where(c => c.Kind == "knowledge"))
    {
        var options = new PrismRagRetrievalOptions { Datasets = k.Datasets, /* retrieval template, failure policy */ };
        if (k.Mode is "provider" or "both") rag.Retrieve(options);
        if (k.Mode is "tools" or "both")    rag.WithRetrievalTools(options);
    }
    foreach (var m in plan.Context.Where(c => c.Kind == "memory")) rag.WithMemory(m.Memory!);
});
```

The endpoint and credential of a binding are not in the plan. They are the tenant's `TenantSettings.PrismRag`, which the Catalogue module projects (L06, section 5). Prism-Agents' settings hold one Prism-RAG binding for a tenant, so version 1.0 of Studio allows an agent to use context layers of one binding; a second binding in one agent is validation finding `CNV-607`.

### 3.3 Pinned names

A delegate or a handoff target must run at the version its parent was published with, and the bindings of Prism-Agents carry a name only. So an agent plan that another agent refers to is stored a second time, under a name that holds its version:

```csharp
public static string Pinned(string name, string version) => $"{(name.Length <= 50 ? name : name[..50])}-p{version[..12]}";
public static bool IsPinned(string name) => PinnedPattern.IsMatch(name);      // …-p[0-9a-f]{12}$
```

| Rule | Detail |
|---|---|
| Who writes it | The compiler of the parent: for each delegate and handoff it emits the target's plan again as an artefact of the parent's version, with `name` = the pinned name. The plan's content is the target's, with its `name` field changed, so its version (the hash) differs from the target's own |
| Uniqueness | Under one pinned name there is exactly one version, because the name holds the first 48 bits of the content it was made from. A collision would put two rows under one name; the unversioned lookup then answers null, and the publication's collision check refuses before that can happen |
| Depth | A pinned plan's own delegates are pinned names already |
| No accident | A design's slug may not end in a segment of the form `p` and twelve hexadecimal digits. The Design module refuses it when a design is created, so that no ordinary name is ever taken for a pinned one |
| When it goes | When Prism-Agents' bindings carry a version (a condition added to STU-DEP-6), the pinned copy is no longer written, and old ones keep resolving |

## 4. The workflow source

```csharp
internal sealed class StudioWorkflowSource(IPublishedArtifactReader artefacts, FlowPlanBuilders builders, FlowPlanCache plans) : IWorkflowDefinitionSource
{
    public async ValueTask<ResolvedWorkflow?> FindAsync(WorkflowLookup lookup, CancellationToken ct)
    {
        if (lookup.Version is null || lookup.TenantId is null || !WorkspaceIds.TryParse(lookup.TenantId, out var workspace)) return null;
        var artefact = await artefacts.FindAsync(workspace, new ArtefactRef(ArtefactKind.Workflow, lookup.Name, lookup.Version), ct);
        return artefact is null ? null
            : new ResolvedWorkflow(new StudioFlowDefinition(artefact, plans.Get(artefact), lookup.Version, builders.For(artefact.Schema))) { TenantId = lookup.TenantId };
    }
}

internal sealed class StudioFlowDefinition(PublishedArtefact artefact, FlowPlan plan, string version, IFlowPlanBuilder builder)
    : IWorkflowDefinition<JsonElement, JsonElement>, INotifyingWorkflow
{
    public string Name => artefact.Ref.Name;
    public string Version => artefact.Ref.Version;
    public NotificationPolicy Notifications { get; } = new() { LogAgentUpdates = true };
    public FailureDisposition Classify(WorkflowFailure failure) => FlowFailures.Classify(failure);
    public ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken ct) =>
        builder.BuildAsync(artefact, plan, version, context, ct);
}
```

`BuiltDefinitionCache` is not extended to workflows: a flow's workflow is built for each instance from its build context, since the gates and the attachments are the instance's. What is kept once per artefact is the plan (`FlowPlanCache`, which `StudioWorkflowSource` passes to the definition), beside the caching reader (section 2), which reads each artefact once.

This is the shape of `SourceBackedWorkflowRegistry` and `SourcedWorkflowDefinition`, with which Prism-RAG's host plugin runs a compiled canvas on Prism AI Workflow today. The context and result types are `JsonElement`: the start context is the run's input, and the result is the flow's output.

`Classify`: a failure whose code is `node.transient` asks for a retry of the instance; every other failure is a dead stop, as in the plugin. A node's own `onError` policy has already run by then.

### 4.1 Building the workflow

```csharp
internal sealed class FlowPlanBuilderV1(NodeCatalogue catalogue, IServiceProvider services) : IFlowPlanBuilder
{
    public async ValueTask<Workflow> BuildAsync(PublishedArtefact artefact, FlowPlan plan, string version, WorkflowBuildContext context, CancellationToken ct)
    {                                                                           // the plan comes from FlowPlanCache, read once per artefact
        var run = await RunActivation.FromInstanceAsync(context, ct);           // the run id is the instance's idempotency key
        var attach = new HostAttacher(context);
        return new FlowWiring(catalogue, services, attach, run).Wire(plan);     // the back half of the moved CanvasCompiler
    }
}
```

`FlowWiring` is the moved compiler from the point where it has a valid graph: it asks each node's factory for an `ExecutorBinding`, wires the edges with `WorkflowBuilder`, and hands each container to its `IContainerNodeCompiler`. Two things are new.

**Attaching to the host.** Each executor is attached through an `IExecutorAttacher`, so that Prism AI Workflow knows the node:

| Node | Attached with | Why |
|---|---|---|
| A step that does work: `agent`, `model`, `categorize`, `tool`, `http-request`, `code`, `retrieval`, `answer`, `memory-*`, `document-generator`, `message` | `context.Node(executor)` | It appears in the instance's graph, and a tenant's gate policy for the node can apply |
| `approval` | Its own executor `context.UngatedNode(executor)`; its decision executor `approval:<node>:decision` `context.Node(decision, gate => …)`, locked | The node's gate holds its decision executor, whose proposal (the rendered question and details) is what approvers see and may change (T7.4) |
| Plumbing: `begin`, `switch`, the data nodes, a container's entry and exit, the adapters around an agent node | `context.UngatedNode(executor)` | A tenant must not be able to put an approval on a variable assignment |
| In tests | `PlainAttacher`, which returns the binding unchanged | The moved compiler tests run on a bare Agent Framework workflow |

**Composite nodes.** A node that is more than one executor is compiled by an `IContainerNodeCompiler`, the moved seam for containers:

| Node | Compiles to |
|---|---|
| `loop`, `iteration`, `parallel` | Moved |
| `agent` | The node's own executor is its `in` and `out`. `in`: renders the node's `prompt` (the run's query otherwise), with the conversation's history before it when the session is `shared`, checks the depth, and sends `AgentNodeCall` to Prism-Agents' node: `context.AgentNode<AgentNodeCall, AgentNodeReply>("agent.<node>", agentName, input, output, agentVersion)` and `builder.AddAgentNode(node)`, which itself is an entry, a request port and a result (`TOut` is a class there, so the reply is a record, not `JsonElement`). `out`: on the reply, writes the answer, the structured output and the usage to the node's outputs, adds the child run's tokens and cost to the flow's, and emits the activation of the node's port. A run that does not complete dead-stops the instance, as Prism-Agents' node does |
| `subflow` | `start`: starts the child instance through `IInstanceLauncher.StartAsync` with the idempotency key `<run>/<node>/<step>`, its input one level deeper and naming its parent, and asks on the node's port `wait:<node>`. `resume`: reads the child's result `{ node, text, output, sources }`, which a flow yields from the node that ended it |
| `approval` | The node's executor renders the question and details and sends `ApprovalProposal` to its decision executor, behind a gate made from the node: assignees (`user:<subject>` as the subject, `group:` and `role:` as groups), `required`, `expiresAfter`, `onExpiry` (`approve` is Prism AI Workflow's AutoApprove; `reject` and `fail` its DeadStop handed back to the node, which takes `expired` or fails), `onRejection` (`branch` is ReturnToNode, `end` DeadStop), `allowModification`. The decision executor reads `ApprovalContext.Current` and answers with `ApprovalVerdict`; the node takes `approved`, `rejected` or `expired` |
| `delay`, `wait-event` | Schedule their time through Prism AI Workflow's `ITimerService` where the host registers one, otherwise a row of `runtime_timers` (STU-DEP-1), and ask on `wait:<node>`; `wait-event` asks for a topic and a correlation key |

A node that waits asks on its port `wait:<node>`, and the instance parks on the request without a lease, as on any request of Prism AI Workflow. The runtime's `FlowWaitLinker` answers it: when the child instance has ended (the runtime sees `workflow.terminated` and looks at the parent the child's input names), when the job `runtime-timers` claims the node's timer every second, when an event of the topic is delivered through `IFlowEvents`, and in a sweep of the instances that wait. This takes the place of the topics `studio.flow.completed` and `studio.timer.fired`: Prism-Agents' composition of Prism AI Workflow runs without its domain-event dispatcher, and a request port parks an instance the same way, as Prism-Agents' agent node does. An iteration's items, when they run as child instances, are started with the key `<run>/<node>/<step>/<index>` and park the run as a subflow does: the Iteration starts at most `parallelism` of them, asks the wait `children` with their instances, and on each answer (the children that have ended, with their results) keeps the results in the workflow's state, starts the next items and asks again until every item has ended. A run that is no workflow instance waits for its items within the step (`IChildRunCoordinator`; `InstanceChildRunCoordinator` in the host, which a sub-agent's delegation also uses).

### 4.2 State

Everything a flow knows is in the workflow's state, so that a checkpoint holds it.

| Scope | Key | Holds |
|---|---|---|
| `run` | `id`, `workspace`, `depth`, `app`, `session`, `mode`, `startedAt`, `deadline` | Set once by `begin` |
| `sys` | The system variables | Set once by `begin` |
| `conv` | Each conversation variable | Initialised from the session, written back to it when the run ends or parks for input |
| `nodes` | A node id | That node's outputs, or a blob handle when they exceed 64 KB |
| `loop:<id>`, `item:<id>` | A container's variables | Scoped to the container |
| `steps` | `count` | Activations so far, for `maxSteps` |
| `usage` | `inputTokens`, `outputTokens`, `cost` | Summed from every node's `NodeUsage` |
| `ask` | A node id | A waiting node's request, until it is answered |

`env` is not state: secret values must not be in a checkpoint. `IEnvironmentVariableSource` supplies it at each activation.

## 5. The executor base

*Moved*: `NodeExecutor : Executor<NodeActivation>`. A node type derives from it and implements `ExecuteAsync`.

```
HandleAsync(activation):
  1. steps.count += 1; if over limits.maxSteps        -> fail the run with run.step_limit
     if now > run.deadline                            -> run.time_limit
     if usage over limits.maxTokens or maxCost        -> run.token_limit, run.cost_limit
  2. emit NodeStartedEvent(nodeId, step)
  3. execution = new NodeExecution(activation, VariableStore, resolved config, run, services)
        resolved config = the plan's config with every reference and template evaluated against state;
        a missing value follows MissingVariablePolicy; a secret is resolved only into a credential field
  4. outcome = ErrorPolicyExecutor(policy from config.onError).ExecuteAsync(attempt => ExecuteAsync(execution))
        a TransientPortException or a timeout may be retried; any other exception is final
        retries wait delayMs, doubled each time, capped at 5 minutes
  5. if outcome.Result.IsWaiting:
        store the request under ask/<nodeId>; raise the request port "input:<nodeId>" or "approval:<nodeId>"; return
        (the workflow parks; on the answer, HandleReplyAsync calls ResumeAsync and continues at step 6)
  6. if outcome.Error is not null:
        action fail    -> emit NodeFailedEvent(handled: false); throw NodeFailedException(code, message)
        action default -> outputs = policy.DefaultOutputs; port = default; emit NodeFailedEvent(handled: true)
        action branch  -> port = "error"; outputs = { code, message }; emit NodeFailedEvent(handled: true)
  7. write outputs to nodes/<nodeId>; add usage
  8. emit NodeCompletedEvent(nodeId, port, duration, usage, inputs summary, outputs summary)   // summaries redact secrets
  9. send NodeActivation(nodeId, port, step) along the edges of that port
```

| Topic | Rule |
|---|---|
| Effects | A node that changes anything outside the run calls `IRunEffectLedger.BeginAsync(workspace, run, key)` first, with `IdempotencyKeys.For(run, nodeId, step, callIndex)`. Both are in the Abstractions, so that the store implements the ledger without referencing the runtime; each call takes the workspace for the table's row-level security. `false` means the effect was begun before: the node then asks the target for the earlier result by the same key where the target supports that, and otherwise fails with `node.effect_uncertain`, which is not retried. The key is also sent to the target as its idempotency key |
| The ledger | `prism_studio.run_effects (workspace_id, run_id, key, state, begun_at, completed_at)`, primary key on the first three, made by migration `0005_runtime.sql`. It is the one table the pack writes. It is outside the workflow's state on purpose: a superstep that is replayed after a crash must find the effect it began. An agent's HTTP tools do not write it: they send the stable `Idempotency-Key` of section 7, and Prism-Agents journals a tool call itself |
| Validation | A factory validates nothing: the validator (L03, section 3) has judged the document before it was published |
| Cancellation | The token of the activation. A node passes it to everything it awaits, and must return within 2 seconds of cancellation |
| Events | `NodeStartedEvent`, `NodeCompletedEvent`, `NodeFailedEvent` and `NodeAttachmentEvent` are workflow events. Prism AI Workflow records them as `custom.*` events of the instance, from where the apps part reads them (L07, section 4) |
| Content in events | The summaries hold at most 2,000 characters of each input and output, and are left out where the workspace does not capture content |

## 6. Node types

A type's descriptor is the built-in one of the canvas library (`Nodes/Descriptors/flow.json`, L01, section 3); an executor's factory (`IWorkflowNodeFactory`) names the type it makes, and only an extension's factory carries a descriptor of its own (`IDescribedNodeFactory`). `GET /catalog/nodes?kind=flow` offers every built-in type; one the host has no factory for fails at build. `begin` is repeatable. `Ports` lists output ports other than `default` and `error`. All are `TypeVersion` 1.

Each type's configuration below is that of its descriptor's schema; every step type also takes `onError`, its error policy (section 5).

| Type | Configuration | Outputs | Ports and waiting | Effects |
|---|---|---|---|---|
| `begin` | `mode`, `greeting`, `inputs[]` (name, label, type, required, options) | `query`, `fields.*`, `files` | — | Writes `run` and `sys` |
| `message` | `text`, `attachments[]` (name, mediaType, blobKey, sizeBytes) | `text` | — | Streams `content.delta`; none outside the run |
| `await-response` | `prompt`, `schema` | The answer's fields | Waits on `input:<id>` | None |
| `approval` | `title`, `details`, `assignees`, `required`, `expiresAfter`, `onExpiry`, `onRejection`, `allowModification` | `decision`, `decidedBy[]`, `comment`, `modified` | `approved`, `rejected`, `expired`. It is a gate of Prism AI Workflow | None |
| `delay` | `duration`, `until` | `firedAt` | Parks | None |
| `wait-event` | `topic`, `match`, `timeout` | `event` | `received`, `timeout` | None |
| `subflow` | `design`, `inputs` | The child's result | Parks | Starts an instance; key `<run>/<node>/<step>` |
| `switch` | `cases[]` (name, rule) | `case` | One for each case, and `else` | None |
| `categorize` | `model`, `query`, `instructions`, `categories[]` (name, description, examples) | `category`, `confidence` | One for each category, and `other` | One model call, structured output |
| `loop` | `variables[]` (name, type, value), `maxCount`, `until` | The loop variables | Container; body scope `loop` | — |
| `iteration` | `items`, `parallelism`, `onItemError` | `results[]`, `errors[]` | Container; body scope `item` | Every item's body is a child run (section 4.1), at most `parallelism` at once, also for a parallelism of 1. Under `fail` no item starts after one has failed, and those running are waited for |
| `parallel` | `waitFor` | Each branch's last outputs, by branch id | Container; joins when all complete, or by `join: any` | — |
| `agent` | `design`, `prompt`, `instructions`, `model`, `history` | `output`, `structured`, `sources[]`, `usage` | Composite. The agent's own approvals and questions park the instance | A governed run of Prism-Agents |
| `model` | `model`, `instructions`, `prompt`, `output` | `text` or the fields | — | One model call through `IModelGateway`, feature `studio.flow.model`, tagged with the run and the node |
| `retrieval` | `layer`, `query`, `topK`, `history` | `passages[]`, `context` (formatted), `sources[]` | `empty` | One call to Prism-RAG `POST /retrieval` with the layer's pinned retrieval template, as the run's user, or its app within the app's datasets. The passages are numbered after those the run retrieved before |
| `answer` | `layer`, `question`, `history`, `showOutput` | `text`, `citations[]`, `sources[]` | `unsupported` | One call to `POST /answers` with the layer's pinned template, streamed to the user when `showOutput` |
| `memory-read` | `memory`, `query`, `topN` | `items[]`, `text` | `empty` | One search of the layer's memory |
| `memory-write` | `memory`, `content`, `role` | `written` (the number of messages) | — | Writes memory, its effect begun in the ledger and its key sent. Prism-RAG's memory route ignores `Idempotency-Key`, so a write begun before a recovery and not known to have finished fails with `node.effect_uncertain` and is not retried |
| `text` | `operation`, `text`, `delimiters`, `removeEmpty` | `parts[]` or `text` | — | None |
| `variable-assigner` | `assignments[]` (variable, operation, value) | — | — | Writes `conv` or `loop` |
| `variable-aggregator` | `sources` | `value` | — | None. Its references never raise `CNV-402` |
| `data-operations` | `operation`, `input`, `fields` | `result` | — | None |
| `list-operations` | `operation`, `input`, `rule`, `by`, `count` | `result`, `count` | — | None |
| `document-generator` | `format`, `fileName`, `content`, `rows` | `file` | — | Writes a blob; emits `NodeAttachmentEvent` |
| `tool` | `tool`, `arguments` | `result` | — | The tool's. The tool's risk applies: a risk that the tenant's policy says needs approval makes this node a gate with that policy's assignees |
| `http-request` | `method`, `url`, `headers`, `credential`, `body`, `timeoutMs`, `responseType` | `status`, `headers`, `body` | — | The request, through the guarded client, with an `Idempotency-Key` header for a method that is not safe |
| `code` | `profile`, `language`, `source`, `inputs`, `outputs[]` (name, type), `timeoutSeconds` | The declared outputs, `stdout` | — | One execution in the sandbox, through Prism-Agents' `ISandboxProvider` |

Node types of the agent, team and context canvases have descriptors and no executor: they are compiled away. `INodeDescriptorSource` supplies them.

The context nodes are `Prism.Studio.Nodes.Context`'s and require the capability `context`. A message's `saveToMemory` and a retrieval over memories, which the moved nodes had, are not kept: a flow writes and reads memory with `memory-write` and `memory-read`.

**The effects, as built (T7.5).** The node pack's nodes with an effect reach their components through interfaces the runtime pack fills: `INodeModels` (Prism Gateway: the run's workspace as the tenant, the feature `studio.flow.model`, the run, the step and the node as the call's tags), `INodeHttp` (the guarded client; a host the workspace allows, through `IFlowHostPolicy`, which the host fills over the workspace's policy and which allows every host until it does; the credential read at the call and replaced by `[redacted]` wherever the answer echoes it), `INodeSandbox` (a sandbox of Prism-Agents of its own for each execution, at the inlined plan's isolation, without a network) and `IRunBlobStore` (in memory until a durable store of run files comes). Each node begins its effect in the ledger (`run_effects`, through `IRunEffectLedger`) with the key `<run>/<node>/<step>/<call>`. A key begun before a recovery goes on where repeating is safe or the target takes the key: model and categorize calls, HTTP requests (a method that is not safe carries `Idempotency-Key`), documents (written under the key), read-only tools. Any other, code and tools with an effect, fails with `node.effect_uncertain`, which the error policy handles and never retries. The tool node is the runtime pack's: a tool the plan marks `always`, or a destructive one, waits behind a locked gate assigned to the workspace's deciders, as an agent's tool does; a rejection gives `approved` false.

## 7. Tool sources

```csharp
internal sealed class PlannedFunction(ToolDescriptorPlan descriptor, Func<AIFunctionArguments, CancellationToken, ValueTask<object?>> invoke) : AIFunction
{
    public override string Name => descriptor.Name;
    public override string Description => descriptor.Description;
    public override JsonElement JsonSchema => descriptor.ParameterSchema;
    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken ct) => invoke(arguments, ct);
}
```

A source supplies `invoke`. The descriptor is always the plan's. An agent's planned tools reach Prism-Agents as one `PlannedToolProvider` (section 3.1), which asks each source for its function at each run with a `ToolActivation` naming the workspace, the agent and the run's services.

**`http`.** Settings: `method`, `url` with `{placeholders}`, `headers`, `query`, `body` (a JSON template), `responsePath`, `credentialPlacement`.

| Step | Does |
|---|---|
| 1 | Binds each argument to its place: a path placeholder (percent-encoded), a query parameter, a header, or a body field. An argument that the settings do not place is refused at registration, not at call time |
| 2 | Builds the address and passes it to the outbound guard. A redirect is followed at most 5 times and each hop is checked |
| 3 | Reads the credential by name at this moment, through `activation.ReadCredential`, and places it: `bearer`, `header:<name>`, `query:<name>`, `basic` |
| 4 | Sends, with the descriptor's timeout, and an `Idempotency-Key` for a tool whose risk is not `ReadOnly` |
| 5 | A status of 2xx: the body, cut to `responsePath` where one is set. 4xx: a tool error the model can read, with the status and at most 2,000 characters of the body. 5xx, a timeout or a connection failure: a transient failure, retried by the descriptor's retry policy |

**`openapi`.** Settings: the description's blob hash, the operation id, and the server address. Registration reads the operation once and stores an `http` source's settings for it, so at run time it is `http`.

**`builtin`.** Settings: the tool's name. `http_fetch`, `file_read`, `file_write` and `file_list` come from `PrismAI.Agents.Tools`. `web_search`, `web_page`, `send_email`, `scholar_search` and `execute_sql` are the moved tool plugins, each now an `IToolSource`.

**`context`.** In `Prism.Studio.Nodes.Context`: Studio's own retrieval tool over the context plane (`ContextToolSource`, through `KnowledgeRuntime`), not that of `PrismAI.Agents.PrismRag`, for a `tool` node of a flow. Settings: the `binding`, the pinned `retrieval` template and the layer's `datasets`; the tool takes a `question` and at most `top_n`, retrieves as the run's user or its app, and is read-only. An agent gets the same through its `knowledge` attachment instead.

`TestAsync` runs a tool's own check (for `http`, the request with the test arguments the registration holds; for a credential, the cheapest authenticated call the source knows) and reports the outcome and the status, never a secret and never a response body beyond 2,000 characters.

## 8. Guardrails and skills

**Guardrails.** `GuardrailRegistry.Create(plan, activation)` finds the factory by `plan.Id` and returns an object that implements one of Prism-Agents' three guardrail interfaces, chosen by the plan's stage. `IGuardrailFactory.Create` takes the settings alone, so the rest reaches the factory through `GuardrailActivation` (L01, section 8): the identifier, the action on a finding (`onFinding`) and the agent's output schema. Every guardrail's `Id` is `<plan.Id>@<plan.Hash[..8]>`, so that an audit record names the exact settings.

| Id | Settings | Verdicts |
|---|---|---|
| `pii.mask` | `kinds[]` (email, phone, card, iban, national-id, ip), `action` | `Change` with the masked text, or `Block`. The patterns are Prism-RAG's personal-data patterns, forked as `PiiPatterns` (ORIGIN.md), not as a redactor |
| `pattern.block` | `patterns[]`, `ignoreCase` | `Block`, naming the pattern's label, never the match |
| `topic.allow` | `topics[]` with descriptions, `model`, `threshold` | `Allowed`, `Block` or `Escalate`. One model call, feature `agents.guardrail.topic` |
| `injection.detect` | `model`, `rules` (on by default), `threshold` | `Allowed`, `Block` or `Escalate`. Rules first; the model only when they are inconclusive, and without a model an inconclusive text passes. It judges the input and tool calls' arguments: Prism-Agents has no stage for a tool's result, so injected data is caught when it would leave in a call |
| `output.schema` | — | `Block` when the answer does not match the agent's declared output |
| `length.limit` | `maxCharacters`, `maxTokens` | `Block`, or `Change` by truncation. Tokens are estimated at four characters each |

A guardrail of the pack judges texts: the input's text, each string of a tool call's arguments, the answer (each string of a structured one). An escalation is a tool call's; at the input or the output it blocks. An input guardrail's block refuses the run at its start (`RunRefusedException`, `guardrail.blocked`), which is Prism-Agents' behaviour.

A guardrail that calls a model takes the client from `Prism.Gateway.IModelGateway` with the run's tenant and tags, so its cost is the run's. A guardrail that fails (its model is unreachable) follows `onError` of its settings: `block` by default.

**Skills.** Not the framework's skills provider: Prism-Agents drops the tools a context provider supplies, so the skills are two parts (STATUS, deviation T8.4). `StudioSkills.ProviderFor(workspace, skills, sandbox, blobs, time)` returns `StudioSkillsProvider`, a context provider that tells the model once per run the skills it may load, each one's name and description from the plan alone; and its `Tools`, one tool provider of the agent (`studio.skills`) with the agent's own tools, each with its declared risk. Both read `StudioSkillsSource`, over the artefact reader's blob interface.

| What | Answered from |
|---|---|
| The list of skills, with name and description | The plan (`skill_versions.front_matter` at publication). Nothing of a skill's body is read until the model asks |
| `load_skill` (read only) | The blob of its `SKILL.md`, with the list of its resources and scripts appended |
| `read_skill_resource` (read only) | The blob at that path, if the version lists it |
| `run_skill_script` (`StateChanging`) | Run in a fresh sandbox session of the plan's sandbox, chosen directly (Prism-Agents' session manager is internal), with the version's files copied in. With no sandbox in the plan the tool is not offered |

A version is numbered as well as hashed, and a plan pins the hash. Loading a skill and reading a resource need no approval. Running a script follows the tenant's approval policy for its risk.

## 9. Limits of a flow

| Limit | Where it is checked | On reaching it |
|---|---|---|
| `maxSteps` | Step 1 of the executor base | The run fails with `run.step_limit` |
| `maxActiveTime` | The same, against `run.deadline`; and as `MaxLifetime` of the instance | `run.time_limit` |
| `maxTokens`, `maxCost` | The same, against the `usage` scope | `run.token_limit`, `run.cost_limit` |
| `maxDepth` | When a `subflow` or an `agent` node starts a child: `run.depth + 1` | `run.depth_limit` |
| An agent node's own limits | Prism-Agents, from the agent plan | The agent run ends with its reason; the node fails or follows `onError` |

An agent node's usage reaches the flow's `usage` scope when the agent's run ends. While it runs, the flow's limit cannot stop it mid-way; the agent's own limits can. The compiler therefore warns when an agent's token limit exceeds what its flow has left by design.
