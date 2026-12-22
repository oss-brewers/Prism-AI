# Agent tools, workflow nodes and context providers

**Level:** Advanced · **Status:** Partly available — the three contracts (`IAgentToolProvider`, `IWorkflowNodeFactory`, `IContextProviderFactory`) and their registration methods exist; nothing calls them yet. Tools arrive with WP-6.8 (R3), MCP with WP-6.9 (R3), nodes with WP-3.11 (R1) and Phase 6 (R3); the workflow host port is designed and arrives with WP-3.15 (R1)

## In short

Prism-RAG's agents, chat assistants and pipelines run on Microsoft Agent Framework. Three ports let a plugin extend that runtime: a **tool provider** gives agents tools to call, a **node factory** adds a node type to the canvas, and a **context provider factory** adds context (memory, knowledge, anything) to every model call of an agent. A fourth port, the **workflow host**, will decide where and how workflow runs are executed and kept durable. All of them use the framework's own types (`AITool`, `Executor`, `AIContextProvider`), so anything built for the framework fits.

## Where these ports live

The three agent-facing ports are in a separate contract assembly, [`PrismRag.Abstractions.Agents`](../../src/BuildingBlocks/PrismRag.Abstractions.Agents), the only contract assembly that references Agent Framework (`Microsoft.Agents.AI.Abstractions` and `Microsoft.Agents.AI.Workflows`, pinned at 1.28.0). A plugin that has nothing to do with agents references only `PrismRag.Abstractions` and never loads the framework.

For the same reason their registration methods are not on `IPluginBuilder`; they are extension methods in `PluginBuilderAgentExtensions`:

| Method | Port id | Adds |
|---|---|---|
| `builder.AddToolProvider<T>()` | `AgentTool` | `T : IAgentToolProvider` |
| `builder.AddNodeFactory<T>()` | `WorkflowNode` | `T : IWorkflowNodeFactory` |
| `builder.AddContextProviderFactory<T>()` | `ContextProvider` | `T : IContextProviderFactory` |

Each adds a singleton with `TryAddEnumerable`, so adding the same type twice has no further effect. After `Register` returns, the loader finds the new service descriptors of these three service types by name, checks that the manifest declares the port, and records them in the registry. Declare the port in the manifest as usual (`PortId.AgentTool`, `PortId.WorkflowNode`, `PortId.ContextProvider`).

How these fit into the runtime as a whole is on [Architecture: AI runtime](../architecture/ai-runtime.md).

## Tools — `IAgentToolProvider`

A tool is something a model can call during a run: search a dataset, fetch a URL, send an email. Tools are `Microsoft.Extensions.AI` `AITool` instances (normally `AIFunction`), so a function made with `AIFunctionFactory.Create` and the tools of an MCP server plug in unchanged.

```csharp
public interface IAgentToolProvider
{
    IReadOnlyList<ToolDescriptor> Describe();
    ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken);
}
```

`Describe` lists the tools without creating them, so the catalogue can show them and the agent editor can configure them:

| `ToolDescriptor` member | Meaning |
|---|---|
| `Name` (required) | The name the model calls it by |
| `Description` (required) | For the model and the person who picks it |
| `ParameterSchema` | JSON Schema of its parameters (`JsonSchemaDocument`, default empty) |
| `SettingsSchema` | JSON Schema of the settings given when the tool is added to an agent |
| `CredentialKinds` | Kinds of credential it needs, for example `api-key` |
| `HasSideEffects` | True when calling it changes something outside the run |
| `RequiresApprovalByDefault` | True when a call waits for a person to approve it unless the agent says otherwise |

`CreateToolsAsync` is called once per activation of an agent node, with a `ToolActivationContext`:

| Member | Meaning |
|---|---|
| `Workspace`, `Run`, `User` | Who the run is for (`WorkspaceId`, `RunId?`, `UserId?`) |
| `Settings` | The tool's settings on this agent node (`JsonElement?`) |
| `HttpClient` | A client that refuses private and link-local addresses and applies the platform's limits. **A tool never builds its own HTTP client** |
| `Sandbox` | The configured `ICodeSandbox`, or null |
| `GetCredentialAsync(kind, cancellationToken)` | The credential of that kind resolved for this tool, or null. **A tool never reads a secret store** |

A small provider, compiled against contract 1.0 (it builds; nothing in the platform calls it yet):

```csharp
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;

namespace Acme.PrismRag.Tools;

/// <summary>Two small tools: one pure, one that reads the web through the platform's guarded client.</summary>
public sealed class TextToolProvider : IAgentToolProvider
{
    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() =>
    [
        new ToolDescriptor { Name = "word_count", Description = "Counts the words in a text." },
        new ToolDescriptor { Name = "page_length", Description = "Fetches a web page and returns its length in characters." },
    ];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The client refuses private and link-local addresses; a tool never builds its own.
        var http = context.HttpClient;

        AITool wordCount = AIFunctionFactory.Create(
            (string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length,
            "word_count",
            "Counts the words in a text.");

        AITool pageLength = AIFunctionFactory.Create(
            async (string url, CancellationToken token) => (await http.GetStringAsync(new Uri(url), token).ConfigureAwait(false)).Length,
            "page_length",
            "Fetches a web page and returns its length in characters.");

        return ValueTask.FromResult<IReadOnlyList<AITool>>([wordCount, pageLength]);
    }
}
```

Register it with `builder.AddToolProvider<TextToolProvider>()` in a plugin declaring `PortId.AgentTool`; `dotnet new prismrag-plugin --kind tool` generates exactly that shape.

What the platform will do around a tool (design 04 §8, delivered by WP-6.8):

| Concern | Design |
|---|---|
| Catalogue | The Agents module's `ToolCatalog` lists descriptors at `/catalog/tools` with their schemas for forms |
| Credentials | Stored as `SecretRef`s through `ISecretStore` (`ToolCredential`, endpoints `/tool-credentials`); revealed only into the activation context for the run; never in prompts, state, events or logs |
| Outbound HTTP | `GuardedHttpClientFactory`: resolves the destination and rejects private, loopback, link-local and metadata addresses unless allow-listed, re-checking after redirects |
| Results | Treated as untrusted data: delimited in the prompt, size-capped, credential values redacted (`ToolResultPolicy`) |
| Approval | `ApprovalToolWrapper` wraps tools that require approval; a pending call becomes an `approval.requested` run event and the run suspends until a person answers |
| Loops | `ToolLoopGuard` stops repeated identical calls after a limit |
| Recovery | After a host loss, work since the last checkpoint repeats; a tool with side effects is given an idempotency key (run, node, step, call index) where it accepts one, otherwise the run asks for confirmation |

**Kit:** `TCK-TOOL` (WP-6.8): schema validity, argument validation, use of the SSRF guard, no credential in results. **Planned first-party tools:** `tools.retrieval` (dataset search with citations), `tools.web`, `tools.http`, `tools.scholar`, `tools.email` (WP-6.8), `tools.code` (WP-6.10), `tools.mcp` (WP-6.9), `tools.sql` (WP-8.10).

## MCP

The Model Context Protocol fits on both sides, with the official `ModelContextProtocol` packages (2.4.0, probed in WP-0.6):

| Side | What | Status |
|---|---|---|
| **Client** | Workspaces register MCP servers (`McpServer`, endpoints `/mcp-servers`). `McpToolProvider`, an `IAgentToolProvider` in the plugin `tools.mcp`, connects over Streamable HTTP or SSE (stdio only when the operator allows it), lists tools as `AIFunction`s and returns them. Connections are pooled per workspace and server; server URLs pass the SSRF guard (`McpUrlPolicy`) | Designed — WP-6.9 (R3) |
| **Server** | The API host serves `/mcp` with `ModelContextProtocol.AspNetCore`, exposing Prism-RAG's own tools under the caller's API key and workspace | Designed — WP-8.8 (R4) |

For an extension you do not trust, an MCP server is the right shape: it runs in its own process, in any language, and the platform reaches it through the guarded client. No in-process plugin is needed.

## Canvas nodes — `IWorkflowNodeFactory`

Agents and custom ingestion pipelines are drawn on a canvas and stored as a JSON document; the platform compiles the document into an Agent Framework `Workflow` (design 04 §4–5). A node factory supplies one node type: what the canvas shows, how a node of that type is validated, and the framework executor that runs it.

```csharp
public interface IWorkflowNodeFactory
{
    NodeDescriptor Descriptor { get; }
    ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph);
    ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context);
}
```

| Type | Members |
|---|---|
| `NodeDescriptor` | `TypeId` (for example `agent.llm`), `DisplayName`, `Category` (`NodeCategory.Agent`, `Ingestion` or `Shared`), `Description`, `ConfigSchema` (the canvas renders the form from it), `Inputs` and `Outputs` (`NodePort(Name, DataType, IsRequired = true, AllowsMultiple = false)`; data types such as `message`, `text`, `chunks`), `UiHints` (`icon`, `colour`) |
| `NodeDefinition(Id, TypeId, Config)` | One node as drawn, with optional `DisplayName`; `Config` is a `JsonElement` |
| `GraphEdge(SourceNodeId, SourcePort, TargetNodeId, TargetPort)` | A connection |
| `GraphValidationContext` | `GraphKind`, `Nodes`, `Edges`, `FindNode(id)`, `IncomingEdges(nodeId, port?)`, `OutgoingEdges(nodeId, port?)`; two nodes may not share an id |
| `NodeBuildContext` | `Workspace`, `ExecutorId` (**the executor must have this id**, so checkpoints and events trace back to the node), `Graph`, `Services` |

`Validate` runs when a graph is saved (after the platform has checked the config against `ConfigSchema`); `CreateExecutor` runs when the graph is compiled. The return type `ExecutorBinding` is Agent Framework's; an `Executor` converts to it implicitly.

A node that compiles against contract 1.0:

```csharp
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;

namespace Acme.PrismRag.Nodes;

/// <summary>A canvas node that turns text into upper case.</summary>
public sealed class UpperCaseNodeFactory : IWorkflowNodeFactory
{
    /// <inheritdoc />
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = "acme.uppercase",
        DisplayName = "Upper case",
        Category = NodeCategory.Shared,
        Description = "Turns its input text into upper case.",
        Inputs = [new NodePort("in", "text")],
        Outputs = [new NodePort("out", "text")],
    };

    /// <inheritdoc />
    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(graph);
        return graph.IncomingEdges(node.Id, "in").Count == 0
            ? ValidationOutcome.Invalid([new ValidationIssue("in", "The input of the node is not connected.")])
            : ValidationOutcome.Valid;
    }

    /// <inheritdoc />
    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new UpperCaseExecutor(context.ExecutorId);
    }

    private sealed class UpperCaseExecutor(string id) : Executor<string, string>(id)
    {
        public override ValueTask<string> HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
            new(message.ToUpperInvariant());
    }
}
```

> **Not yet a real node.** The sample shows the contract, not the node protocol. In the design, edges carry a small `NodeActivation(FromNodeId, Port, Step)` message, node outputs live in workflow state (scope `nodes`), and every node executor derives from `NodeExecutor`, which enforces step, time and token limits, resolves inputs from the variable store, emits `node.started`/`node.completed`/`node.failed` events and applies the node's error policy (design 04 §5.1–5.2). Those types arrive with the canvas compiler, WP-3.5 (R1). A node written before then will need to move onto `NodeExecutor`. Also note the framework finding of WP-0.6: an executor may yield only the output types it declares.

**Kit:** `TCK-NODE` — config schema validity, validation messages, the executor handles its declared message types, node state round-trips through a checkpoint. It is first derived by the pipeline node factories of WP-3.11, then by every node of Phase 6. **Planned first-party nodes:** `nodes.builtin` — pipeline nodes (Begin, Parser, chunkers, Transformer, Compiler, Indexer) with WP-3.11, flow and data nodes WP-6.5, Agent, Categorize and Retrieval WP-6.6, Iteration, Loop and Parallel WP-6.7, more with WP-8.10. A new node appears in the canvas palette from the catalogue endpoint with its form generated from the schema (design 03 §13.4).

## Context providers — `IContextProviderFactory`

A context provider adds to the context of each model call an agent makes: retrieved knowledge, remembered facts, attached files. Agent Framework defines `AIContextProvider` (`ProvideAIContextAsync`, `StoreAIContextAsync`, returning instructions, messages and tools); a factory creates one per agent.

```csharp
public interface IContextProviderFactory
{
    string Id { get; }                                                  // what an agent definition refers to the provider by
    AIContextProvider Create(ContextProviderActivationContext context);
}
```

`ContextProviderActivationContext` gives `Workspace`, `User`, `Settings` (`JsonElement?`, the provider's settings on this agent) and `Services` (the run's services, for the provider's own dependencies).

The platform's own providers are built into `PrismRag.AI` and the modules rather than registered as plugins: `KnowledgeContextProvider` (retrieval with citations, WP-4.8, R1), `MemoryContextProvider` (WP-7.8, R4, built), `AttachmentContextProvider` and `VariableContextProvider` (design 04 §3.2). The framework's `CompactionProvider`, `TodoProvider` and `AgentSkillsProvider` are used unchanged. How the agent factory will discover plugin-supplied factories and how an agent definition selects one by `Id` is not yet set out in a work package; treat this port as the least settled of the three.

## The workflow host port

**Status:** Designed — not in contract 1.0. The port, its in-memory implementation and `TCK-WORKFLOWHOST` arrive with WP-3.15 (R1); the built-in host with WP-3.6 (R1); the Prism Workflow host with WP-6.18 (R3). Decision: [ADR-028](../../../design/09-architecture-decision-records.md).

Every run (an agent run, a pipeline run, a compilation run) goes through `IWorkflowRunService` in `PrismRag.AI`. That service owns what a run *means* to the product: the definition version, admission and quotas, the `runs` row, public run events, limits. The **workflow host** owns what keeps a run *alive*: executing supersteps, which replica holds the run, pending requests, the stored event history, and take-over after a crash.

```csharp
// Design sketch (design 03 §7.7); names are normative, the contract does not exist yet.
public interface IWorkflowHost
{
    WorkflowHostDescriptor Descriptor { get; }
    Task StartAsync(HostStartRequest request, CancellationToken ct);       // the caller chooses the run id; a second start is ignored
    Task ReplyAsync(RunId run, HostReply reply, CancellationToken ct);     // idempotent on the request id; continues on any replica
    Task CancelAsync(RunId run, CancellationToken ct);
    IAsyncEnumerable<HostEvent> ObserveAsync(RunId run, long afterSequence, CancellationToken ct);
    Task<HostRunState?> GetStateAsync(RunId run, CancellationToken ct);
    Task<HealthReport> CheckHealthAsync(CancellationToken ct);
}
```

| Piece | Role |
|---|---|
| `HostStartRequest(Run, Workspace, Workflow, Input, Mode)` | `HostStartMode` `Interactive` (begin now in this process) or `Detached` (any replica with the `runs` role) |
| `WorkflowRef(DefinitionId, VersionHash, Kind)` | What a host stores of a workflow — never the graph |
| `IWorkflowSource` | Implemented by `PrismRag.AI`; the host asks it to rebuild the graph for every start, resume and recovery, which is what lets a run resume in another process |
| `IHostRunObserver` | Implemented by `PrismRag.AI`; called at least once whenever a run comes to rest, to project the `runs` row and publish `RunCompleted` |
| `HostEvent(Run, Sequence, At, Kind, ExecutorId, Payload)` | Stored with a gap-free sequence before delivery; kinds such as `run.started`, `agent.update`, `request`, `run.output` |
| `WorkflowHostCapabilities` | `ApprovalPolicies`, `ExternalOperations`, `Rerun`; nothing in the platform depends on them |
| Checkpoints | A host takes `ICheckpointStore<JsonElement>` from the container (the platform registers `PostgresCheckpointStore`), so checkpoints have one format and one home |

Providers, selected by `PrismRag:Plugins:WorkflowHost:Provider` (required once the port exists):

| Provider | Key | Status |
|---|---|---|
| `workflowhost.inprocess` — runs in the API and worker hosts with the PostgreSQL tables `runs`, `run_events`, `pending_requests`, `workflow_checkpoints` | `inprocess` | Designed — WP-3.6 (R1) |
| `workflowhost.memory` — in `testing.memory`, two instances can share state to stand for two replicas | `memory` | Designed — WP-3.15 (R1) |
| `workflowhost.prismworkflow` — Prism Workflow, the repository owner's durable workflow host on Agent Framework, with six stores on PostgreSQL under row-level security | `prismworkflow` | Designed — WP-6.18 (R3), after the probe WP-3.14, which waits for Prism Workflow to move to .NET 10 and the pinned Agent Framework version |

`TCK-WORKFLOWHOST` will prove, on the kit's own workflows: events in order with gap-free sequences, stored before delivery; late observers replay then follow, on another replica too; a request suspends the run with no process holding it, and a reply resumes it elsewhere, a second reply ignored; cancel while running and while suspended; take-over from the last checkpoint without repeating finished supersteps; never two replicas on one run; idempotent start; detached starts picked up; the observer called for every resting state; no cross-workspace access.

## Related

- [The plugin model](README.md), [Port reference](port-reference.md), [Writing a plugin](writing-a-plugin.md), [Conformance kits](conformance-kits.md)
- [Architecture: AI runtime](../architecture/ai-runtime.md), [decision digest](../architecture/decisions.md)
- [Guide: agents and workflows](../guide/agents-and-workflows.md), [tools, MCP and sandbox](../guide/tools-mcp-and-sandbox.md), [memory](../guide/memory.md)
- Specification: [design 03 §7.7](../../../design/03-plugin-architecture.md#77-agents-tools-and-sandbox), [design 04 — AI runtime](../../../design/04-ai-runtime-agent-framework.md) (§3 agents, §5 compilation, §6.7 the workflow host port, §8 tools, §9 MCP); [implementation phase 6](../../../implementation/07-phase-6-agents-and-workflows.md)
