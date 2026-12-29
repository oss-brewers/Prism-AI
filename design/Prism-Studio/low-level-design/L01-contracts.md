# L01 — Contracts

The public types of `Prism.Studio.Abstractions`. Everything else in Studio is written against them. The project references `Microsoft.Extensions.AI.Abstractions` and the `Microsoft.Extensions` abstraction packages, and nothing of the suite.

## 1. Identifiers and results

```csharp
namespace Prism.Studio;

public readonly record struct WorkspaceId(string Value);          // the slug; the suite's tenant identifier
public readonly record struct SolutionId(Guid Value);
public readonly record struct DesignId(Guid Value);
public readonly record struct DesignVersionId(Guid Value);
public readonly record struct AppId(Guid Value);
public readonly record struct SessionId(Guid Value);
public readonly record struct RunId(string Value);                // the suite's run identifier, opaque, time-ordered

public sealed record Principal(WorkspaceId Workspace, string Subject, PrincipalKind Kind)
{
    public IReadOnlyList<string> Groups { get; init; } = [];
    public IReadOnlySet<string> Permissions { get; init; } = FrozenSet<string>.Empty;   // of the component being called
}
public enum PrincipalKind { User, App, Service, System }

public readonly struct Result<T> { /* IsSuccess, Value, Error; implicit conversions from T and Error */ }
public sealed record Error(string Code, string Message, ErrorKind Kind)
{
    public bool Retryable { get; init; }
    public IReadOnlyList<FieldError> Fields { get; init; } = [];
}
public sealed record FieldError(string Field, string Code, string Message);
public enum ErrorKind                                              // one for each status of L09, section 6
{
    Unexpected,        // 500
    Validation,        // 400
    Unauthenticated,   // 401
    Forbidden,         // 403
    NotFound,          // 404
    Conflict,          // 409
    PreconditionFailed,// 412
    TooLarge,          // 413
    Unprocessable,     // 422
    Locked,            // 423
    Limit,             // 429
    NotSupported,      // 501
    Unavailable,       // 503
}
```

`WorkspaceId` is validated on construction: `^[a-z][a-z0-9]*(-[a-z0-9]+)*$`, 3 to 40 characters. The values `default` and `0` are refused, because Prism AI Workflow gives both a meaning of its own (`Tenancy.Default`, `Tenancy.AllTenants`).

There is no `UserId` here: the kernel's strongly typed `UserId` (`Prism.Studio.Kernel`) serves the modules, and `Principal` carries the subject as text.

## 2. The canvas document

*Moved* from `PrismRag.AI.Canvas` (`CanvasModel.cs`), with the changes marked.

```csharp
namespace Prism.Studio.Canvas;

[JsonConverter(typeof(JsonStringEnumConverter<CanvasKind>))]
public enum CanvasKind                                   // changed: was Agent, Pipeline
{
    [JsonStringEnumMemberName("agent")]   Agent = 0,     // new meaning: one agent and its attachments
    [JsonStringEnumMemberName("team")]    Team = 1,      // new
    [JsonStringEnumMemberName("flow")]    Flow = 2,      // was "agent" in 1.0
    [JsonStringEnumMemberName("context")] Context = 3,   // was "pipeline" in 1.0
}

public sealed record CanvasVariable(string Key, string Type = "string", JsonElement? Default = null);

public sealed record CanvasEnvironmentVariable(string Key, bool Secret = false)
{
    public string? Credential { get; init; }             // new: the name of a secret or tool credential; required when Secret
    public string? Value { get; init; }                  // new: a plain value; forbidden when Secret
}

public sealed record CanvasVariables
{
    public IReadOnlyList<CanvasVariable> Conversation { get; init; } = [];
    public IReadOnlyList<CanvasEnvironmentVariable> Environment { get; init; } = [];
}

public sealed record CanvasNode(string Id, string Type)
{
    public JsonElement Config { get; init; } = CanvasJson.EmptyObject;   // holds "onError" where the node has a policy
    public string? Name { get; init; }
    public CanvasGraph? Body { get; init; }                               // a container's inner graph
}

public sealed record CanvasEdge(string From, string To)
{
    public const string DefaultPort = "default";
    public string? Port { get; init; }                                    // null means DefaultPort
    [JsonIgnore] public string SourcePort => Port ?? DefaultPort;
    public static bool IsContainerPort(string? port) => port is not null && port.Contains(':', StringComparison.Ordinal);
}

public sealed record CanvasGraph(IReadOnlyList<CanvasNode> Nodes, IReadOnlyList<CanvasEdge> Edges);

public sealed record CanvasDocument
{
    public const string CurrentSchemaVersion = "2.0";                     // changed: was "1.0"
    public string SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required CanvasKind Kind { get; init; }
    public JsonElement Settings { get; init; } = CanvasJson.EmptyObject;  // new
    public CanvasVariables Variables { get; init; } = new();
    public required IReadOnlyList<CanvasNode> Nodes { get; init; }
    public IReadOnlyList<CanvasEdge> Edges { get; init; } = [];
    public JsonElement? Layout { get; init; }
    [JsonExtensionData] public IDictionary<string, JsonElement>? Extra { get; init; }   // unknown properties, kept
    [JsonIgnore] public CanvasGraph Graph => new(Nodes, Edges);
}
```

In version 1.0 an environment entry had no value in the document: values came from `IEnvironmentVariableSource` at run time. In 2.0 a plain entry may carry its value, and a secret entry names where its value is. The source interface stays, and reads the secret store for the second.

### 2.1 Settings by kind

`Settings` is read through a typed view. An unknown property is a finding, not an exception.

```csharp
public sealed record LimitSettings
{
    public int? MaxSteps { get; init; }
    public long? MaxTokens { get; init; }
    public decimal? MaxCost { get; init; }
    public TimeSpan? MaxActiveTime { get; init; }
    public int? MaxDepth { get; init; }
    public int? MaxAgents { get; init; }
}

public sealed record AgentCanvasSettings { }                              // an agent's settings are its "agent" node's config

public sealed record TeamCanvasSettings
{
    public required TeamPattern Pattern { get; init; }                    // supervisor, handoff, sequential, concurrent, group
    public int MaxTurns { get; init; } = 12;                              // group only; 2 to 100
    public LimitSettings Limits { get; init; } = new();
}

public sealed record FlowCanvasSettings
{
    public LimitSettings Limits { get; init; } = new();                   // MaxSteps default 500, MaxActiveTime default 30 min
}

public sealed record ContextCanvasSettings
{
    public required string Binding { get; init; }                         // a context binding of the workspace
}
```

## 3. Node contracts

*Moved* from `PrismRag.Abstractions.Agents` (`WorkflowNodes.cs`) and `PrismRag.AI.Canvas` (`NodeExecutor.cs`), extended.

```csharp
namespace Prism.Studio.Nodes;

public sealed record NodePort(string Name, string DataType, bool IsRequired = true, bool AllowsMultiple = false);
public sealed record NodeValue(string Name, string Type = NodeValueTypes.Any, string? Description = null);

public static class NodeValueTypes
{
    public const string String = "string", Number = "number", Boolean = "boolean",
                        Object = "object", Array = "array", Any = "any";
    public const string File = "file";                                    // new: a blob handle
}

public sealed record NodeDescriptor
{
    public required string TypeId { get; init; }
    public required string DisplayName { get; init; }
    public required string Category { get; init; }                        // changed: a category's id, below
    public string? Description { get; init; }
    public JsonSchemaDocument ConfigSchema { get; init; } = JsonSchemaDocument.Empty;
    public IReadOnlyList<NodePort> Inputs { get; init; } = [];
    public IReadOnlyList<NodePort> Outputs { get; init; } = [];
    public string? ConfiguredOutputs { get; init; }                       // a pointer into config whose items are extra output ports
    public IReadOnlyList<NodeValue> OutputValues { get; init; } = [];
    public string? ConfiguredValues { get; init; }                        // a pointer into config whose items are extra output values
    public string? BodyScope { get; init; }                               // "loop" or "item", for a container
    public IReadOnlyList<NodeValue> BodyValues { get; init; } = [];
    public IReadOnlyList<string> RequestPorts { get; init; } = [];        // "input", "approval"
    public bool Repeatable { get; init; } = true;
    public IReadOnlyDictionary<string, string> UiHints { get; init; } = FrozenDictionary<string, string>.Empty;

    // New in Studio
    public IReadOnlyList<CanvasKind> Kinds { get; init; } = [CanvasKind.Flow];
    public string TypeVersion { get; init; } = "1";
    public string Provider { get; init; } = "studio";                     // "studio", "prism-rag", or a package id
    public IReadOnlyList<string> Requires { get; init; } = [];            // capabilities: "context", "sandbox", "memory"
    public NodeRole Role { get; init; } = NodeRole.Step;                  // Step, Container, Hub, Attachment, Member, Stage
}

// Category is a string, the id of one of the catalogue's categories (NodeCategories): control, ai, logic, people, integration, output,
// data, context, attachments, team, ingestion, retrieval. The moved NodeCategory (Agent, Ingestion, Shared) is replaced by Kinds (T5.3).

public sealed record NodeDefinition(string Id, string TypeId, JsonElement Config) { public string? DisplayName { get; init; } }

public interface IWorkflowNodeFactory                                     // one for each executable node type
{
    NodeDescriptor Descriptor { get; }
    ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph);
    ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context);   // Microsoft.Agents.AI.Workflows
}

public interface INodeDescriptorSource                                    // new: for node types that are never executed
{
    IReadOnlyList<NodeDescriptor> Describe();                             // attachments of an agent canvas, stages of a context canvas,
}                                                                         // a node pack's descriptor file; read once, at start-up

public abstract class NodeBuildContext
{
    public abstract WorkspaceId Workspace { get; }
    public abstract string ExecutorId { get; }
    public abstract GraphValidationContext Graph { get; }
    public abstract IServiceProvider Services { get; }
    public abstract FlowPlanNode Plan { get; }                            // new: the resolved node of the flow plan
}

public interface IContainerNodeCompiler                                   // loop, iteration, parallel
{
    string TypeId { get; }
    ContainerBinding Compile(ContainerCompilation compilation);
}
```

`NodeExecutor` keeps its shape: it derives from `Executor<NodeActivation>`, a concrete node overrides `ExecuteAsync(NodeExecution, CancellationToken)` and, where it waits, `ResumeAsync(NodeExecution, JsonElement reply, CancellationToken)`, and returns a `NodeResult(Port) { Outputs, Usage, IsWaiting }`. L05, section 5, specifies its lifecycle.

```csharp
public sealed record NodeActivation(string FromNodeId, string Port, int Step);
public sealed record NodeResult(string Port)
{
    public static NodeResult Default { get; } = new(CanvasEdge.DefaultPort);
    public static NodeResult Waiting { get; } = new(CanvasEdge.DefaultPort) { IsWaiting = true };
    public JsonElement? Outputs { get; init; }
    public NodeUsage? Usage { get; init; }
    public bool IsWaiting { get; init; }
}
public sealed record NodeUsage(long InputTokens, long OutputTokens) { public decimal? Cost { get; init; } }   // Cost is new
```

## 4. Findings

```csharp
namespace Prism.Studio.Canvas.Validation;

public enum FindingSeverity { Error, Warning, Info }

public sealed record Finding(string Code, FindingSeverity Severity, string? NodeId, string Pointer, string MessageKey)
{
    public IReadOnlyDictionary<string, string> Arguments { get; init; } = FrozenDictionary<string, string>.Empty;
    public string? FixKey { get; init; }
    public string? RelatedNodeId { get; init; }
}
```

A finding carries keys and arguments, not text. The server renders it in the caller's language for the API, and the client renders its own from the same keys, so that the two validators give the same words.

## 5. Plans

A plan is what a compiler writes and a builder of the runtime pack reads. Each is a record that serialises to the JSON of [design 04](../design/04-compilation-and-publishing.md). Property order in the canonical form is alphabetical (L03, section 1), so a record's declaration order has no effect on a hash.

### 5.1 Agent plan

```csharp
namespace Prism.Studio.Plans;

public sealed record AgentPlan
{
    public const string Schema = "prism.studio/agent/1";
    public string Plan { get; init; } = Schema;
    public required string Name { get; init; }                            // <solution>--<design>
    public string? Description { get; init; }
    public required string Instructions { get; init; }                    // a template
    public required ModelPlan Model { get; init; }
    public LimitSettings Limits { get; init; } = new();
    public IReadOnlyList<ToolPlan> Tools { get; init; } = [];
    public IReadOnlyList<McpPlan> Mcp { get; init; } = [];
    public IReadOnlyList<ContextBindingPlan> Context { get; init; } = [];
    public IReadOnlyList<SkillPlan> Skills { get; init; } = [];
    public IReadOnlyList<GuardrailPlan> Guardrails { get; init; } = [];
    public SandboxPlan? Sandbox { get; init; }
    public OutputPlan Output { get; init; } = OutputPlan.Text;
    public IReadOnlyList<DelegatePlan> Delegates { get; init; } = [];
    public IReadOnlyList<HandoffPlan> Handoffs { get; init; } = [];
    public string HandoffHistory { get; init; } = "DropHandoffCalls";     // Prism.Agents.HandoffHistory by name
    public CompactionPlan? Compaction { get; init; }
    public string OutputRelease { get; init; } = "Streaming";             // or "AfterGuardrails"
}

public sealed record ModelPlan(string Target)                             // "route:<name>", "default:chat", or "connection/model"
{
    public IReadOnlyList<string> Fallbacks { get; init; } = [];           // "connection/model"
    public ModelParametersPlan Parameters { get; init; } = new();
}
public sealed record ModelParametersPlan
{
    public double? Temperature { get; init; }  public double? TopP { get; init; }
    public double? PresencePenalty { get; init; }  public double? FrequencyPenalty { get; init; }   // additional options, as ChatOptions names them
    public int? MaxOutputTokens { get; init; }  public string? ReasoningEffort { get; init; }
}

public sealed record ToolPlan(string Ref, string Hash)
{
    public required ToolSourcePlan Source { get; init; }
    public required ToolDescriptorPlan Descriptor { get; init; }
    public string? Credential { get; init; }                              // a credential's name
    public ToolApproval Approval { get; init; } = ToolApproval.Policy;    // Policy, Always
}
public sealed record ToolSourcePlan(string Kind) { public JsonElement Settings { get; init; } }   // "builtin", "http", "openapi", "context", …
public sealed record ToolDescriptorPlan                                   // mirrors Prism.Agents.Tools.ToolDescriptor, as data
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required JsonElement ParameterSchema { get; init; }
    public required string Risk { get; init; }                            // ReadOnly, StateChanging, Destructive
    public int TimeoutSeconds { get; init; } = 60;
    public int MaxResultBytes { get; init; } = 65536;
    public string OnOverflow { get; init; } = "Truncate";                 // Prism-Agents' values: Truncate, Store
    public bool ErrorsEndRun { get; init; }
    public bool? ParallelSafe { get; init; }
    public IReadOnlyList<string> CredentialKinds { get; init; } = [];
}

public sealed record McpPlan(string Server, string PinnedToolsHash) { public IReadOnlyList<string> Tools { get; init; } = []; }

public sealed record ContextBindingPlan(string Kind, string Binding)      // Kind: "knowledge" or "memory"
{
    public string? Retrieval { get; init; }                               // "name@version" of a retrieval template
    public IReadOnlyList<string> Datasets { get; init; } = [];
    public string Mode { get; init; } = "provider";                       // provider, tools, both
    public string OnFailure { get; init; } = "continue";                  // continue, fail
    public string? Memory { get; init; }
    public string Access { get; init; } = "read";                         // read, write, read-write
}

public sealed record SkillPlan(string Name, string Version);              // Version: the content hash
public sealed record GuardrailPlan(string Id, string Hash, string Stage)  // Stage: input, toolCall, output
{
    public JsonElement Settings { get; init; }
    public string OnFinding { get; init; } = "block";                     // block, change, escalate
    public IReadOnlyList<string> EscalateTo { get; init; } = [];
}
public sealed record SandboxPlan(string Profile, string Hash)
{
    public required string Isolation { get; init; }                       // Prism.Agents.Sandbox isolation level by name
    public bool CodeExecution { get; init; }
    public JsonElement Limits { get; init; }
    public IReadOnlyList<string> AllowedDestinations { get; init; } = [];
}
public sealed record OutputPlan(string Mode)                              // "text" or "schema"
{
    public static OutputPlan Text { get; } = new("text");
    public string? Name { get; init; }  public JsonElement? Schema { get; init; }  public string SchemaMode { get; init; } = "Native";   // Prism-Agents' output modes: Native, Validated
}
public sealed record DelegatePlan(string Agent, string Version, string Description, string Risk)    // Agent is a pinned name: L05, section 3.3
{
    public bool PassConversation { get; init; }  public bool FailureEndsRun { get; init; }  public int MaxResultBytes { get; init; } = 65536;
}
public sealed record HandoffPlan(string Agent, string Version, string Description);                 // Agent is a pinned name
public sealed record CompactionPlan(string Strategy)                      // none, drop-oldest (or sliding-window), summarise, automatic
{ public int KeepTurns { get; init; } = 12;  public int? TargetTokens { get; init; } }
```

### 5.2 Flow plan

```csharp
public sealed record FlowPlan
{
    public const string Schema = "prism.studio/flow/1";
    public string Plan { get; init; } = Schema;
    public required string Name { get; init; }
    public required string Version { get; init; }                         // "n.0.0", or "0.0.0-test.<hash>"
    public required string DocumentHash { get; init; }
    public FlowMode Mode { get; init; }                                   // Conversational, Task, Webhook: from the begin node
    public LimitSettings Limits { get; init; } = new();
    public CanvasVariables Variables { get; init; } = new();
    public required FlowPlanGraph Graph { get; init; }
}

public sealed record FlowPlanGraph(IReadOnlyList<FlowPlanNode> Nodes, IReadOnlyList<CanvasEdge> Edges);

public sealed record FlowPlanNode(string Id, string Type, string TypeVersion)
{
    public JsonElement Config { get; init; }                              // resolved: no slug of a design or a catalogue item is left
    public FlowPlanGraph? Body { get; init; }
    public IReadOnlyList<ResolvedRef> References { get; init; } = [];     // what this node needs at build time
}

public sealed record ResolvedRef(string Kind, string Name)                // Kind: agent, workflow, tool, sandbox, context, credential
{
    public string? Version { get; init; }
    public JsonElement? Inline { get; init; }                             // a tool plan, a sandbox plan
}
```

### 5.3 Context plan

Not stored as an artefact. It is what the context compiler returns and what the publication sends to Prism-RAG.

```csharp
public sealed record ContextPlan
{
    public required string Binding { get; init; }
    public IReadOnlyList<DatasetRequest> Datasets { get; init; } = [];
    public IReadOnlyList<SourceRequest> Sources { get; init; } = [];
    public IReadOnlyList<MemoryRequest> Memories { get; init; } = [];
    public IReadOnlyList<TemplateDocument> Templates { get; init; } = []; // ingestion, extraction, compilation, retrieval
    public IReadOnlyList<SkillPackage> Skills { get; init; } = [];
    public IReadOnlyList<DatasetPin> Pins { get; init; } = [];            // which ingestion templates a dataset pins, in order
}
public sealed record TemplateDocument(string Kind, string Name, JsonElement Body) { public string? Identity { get; init; } }
```

## 6. Artefacts

```csharp
namespace Prism.Studio.Artefacts;

public enum ArtefactKind { Agent, Workflow }

public sealed record ArtefactRef(ArtefactKind Kind, string Name, string Version);

public sealed record PublishedArtefact(WorkspaceId Workspace, ArtefactRef Ref)
{
    public required string Schema { get; init; }                          // the plan's schema, e.g. "prism.studio/agent/1"
    public required ReadOnlyMemory<byte> Content { get; init; }           // the canonical JSON, UTF-8
    public required string ContentHash { get; init; }                     // SHA-256 of Content, lower-case hexadecimal
    public DesignVersionId? DesignVersion { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }                       // a test artefact
}

public interface IPublishedArtifactReader
{
    ValueTask<PublishedArtefact?> FindAsync(WorkspaceId workspace, ArtefactRef reference, CancellationToken ct);
    ValueTask<PublishedArtefact?> FindOnlyVersionAsync(WorkspaceId workspace, string pinnedName, CancellationToken ct);   // L05, section 3.3
    ValueTask<Stream?> OpenBlobAsync(WorkspaceId workspace, string hash, CancellationToken ct);
}

public interface IPublishedArtifactWriter                                 // the Publishing module's side
{
    ValueTask<bool> AddAsync(PublishedArtefact artefact, CancellationToken ct);   // false when it existed already
}
```

## 7. Planes

Every member takes the `Principal` it acts for. A binding uses it to build the `ClaimsPrincipal` or the token that the component is given (L06, section 2).

```csharp
namespace Prism.Studio.Planes;

public interface IPlane
{
    string Component { get; }                                             // "prism-gateway", "prism-agents", "prism-workflow", "prism-rag"
    bool IsAvailable { get; }
    ValueTask<PlaneHealth> CheckAsync(CancellationToken ct);              // reachable, version, supported
}

public interface IModelPlane : IPlane
{
    ValueTask<Versioned<ModelSettings>?> GetSettingsAsync(Principal by, CancellationToken ct);
    ValueTask<Versioned<ModelSettings>> UpdateSettingsAsync(Principal by, ModelSettings settings, int expectedVersion, CancellationToken ct);
    ValueTask<ConnectionCheckResult> CheckConnectionAsync(Principal by, string connection, CancellationToken ct);
    ValueTask<ModelQuotas> GetQuotasAsync(Principal by, CancellationToken ct);
    ValueTask UpdateQuotasAsync(Principal by, ModelQuotas quotas, CancellationToken ct);
    ValueTask<IReadOnlyList<ModelInfo>> ListModelsAsync(Principal by, string connection, CancellationToken ct);
    ValueTask<ModelInfo?> DescribeAsync(Principal by, string modelRef, CancellationToken ct);
    ValueTask<RouteInfo?> ResolveAsync(Principal by, string target, CancellationToken ct);
    ValueTask<decimal?> EstimateCostAsync(Principal by, string modelRef, long inputTokens, long outputTokens, CancellationToken ct);
    ValueTask<IReadOnlyList<UsageSumRow>> SumUsageAsync(Principal by, UsageSumRequest request, CancellationToken ct);
    ValueTask<UsagePageResult> QueryUsageAsync(Principal by, UsageQueryRequest request, CancellationToken ct);
    ValueTask<IChatClient> GetChatClientAsync(Principal by, string target, string feature, ModelTags tags, CancellationToken ct);
    ValueTask<ErasureReport> DeleteTenantAsync(Principal by, CancellationToken ct);
    ValueTask ExportTenantAsync(Principal by, Stream destination, CancellationToken ct);
}

public interface IAgentPlane : IPlane
{
    ValueTask EnsureTenantAsync(Principal by, CancellationToken ct);
    ValueTask<Versioned<AgentTenantSettings>> GetTenantSettingsAsync(Principal by, CancellationToken ct);
    ValueTask<Versioned<AgentTenantSettings>> UpdateTenantSettingsAsync(Principal by, AgentTenantSettings settings, int expectedVersion, CancellationToken ct);
    ValueTask UpdateApprovalPolicyAsync(Principal by, ApprovalPolicyDto policy, CancellationToken ct);

    ValueTask<AgentRunStarted> StartRunAsync(Principal by, AgentRunStart start, CancellationToken ct);
    ValueTask<AgentRunInfo?> GetRunAsync(Principal by, RunId run, CancellationToken ct);
    IAsyncEnumerable<ComponentEvent> ReadEventsAsync(Principal by, RunId run, long afterSequence, bool follow, bool includeTree, CancellationToken ct);
    ValueTask<IReadOnlyList<PendingItem>> GetPendingAsync(Principal by, RunId run, CancellationToken ct);
    ValueTask AnswerAsync(Principal by, RunId run, string requestId, JsonElement answer, CancellationToken ct);
    ValueTask DecideAsync(Principal by, RunId run, string requestId, ApprovalDecision decision, CancellationToken ct);
    ValueTask CancelAsync(Principal by, RunId run, string? reason, CancellationToken ct);
    ValueTask SuspendAsync(Principal by, RunId run, string? reason, CancellationToken ct);
    ValueTask ResumeAsync(Principal by, RunId run, string? reason, CancellationToken ct);
    ValueTask<IReadOnlyList<PendingItem>> ListApprovalsAsync(Principal by, ApprovalQuery query, CancellationToken ct);

    ValueTask WriteAuditAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct);
    ValueTask<AuditPage> QueryAuditAsync(Principal by, AuditQuery query, CancellationToken ct);
    ValueTask<AuditVerification> VerifyAuditAsync(Principal by, AuditRange range, CancellationToken ct);
    ValueTask ExportAuditAsync(Principal by, AuditRange range, Stream destination, CancellationToken ct);

    ValueTask<OperationRef> DeleteSessionAsync(Principal by, string agentSession, CancellationToken ct);
    ValueTask<OperationRef> DeleteUserDataAsync(Principal by, string subject, CancellationToken ct);
    ValueTask<OperationRef> DeleteTenantAsync(Principal by, CancellationToken ct);
    ValueTask<SandboxProbeResult> ProbeSandboxAsync(Principal by, SandboxPlan sandbox, CancellationToken ct);
    ValueTask<SandboxRunResult> RunInSandboxAsync(Principal by, SandboxPlan sandbox, SandboxRunRequest request, CancellationToken ct);
}

public interface IRunPlane : IPlane
{
    ValueTask<FlowRunStarted> StartAsync(Principal by, FlowRunStart start, CancellationToken ct);
    ValueTask<FlowRunInfo?> GetAsync(Principal by, string instanceId, CancellationToken ct);
    IAsyncEnumerable<ComponentEvent> ReadEventsAsync(Principal by, string instanceId, long afterSequence, bool follow, CancellationToken ct);
    ValueTask<IReadOnlyList<PendingItem>> GetRequestsAsync(Principal by, string instanceId, CancellationToken ct);
    ValueTask RespondAsync(Principal by, string instanceId, string requestId, JsonElement response, CancellationToken ct);
    ValueTask<IReadOnlyList<PendingItem>> ListApprovalsAsync(Principal by, ApprovalQuery query, CancellationToken ct);
    ValueTask DecideAsync(Principal by, string approvalId, ApprovalDecision decision, CancellationToken ct);
    ValueTask CancelAsync(Principal by, string instanceId, string? reason, CancellationToken ct);
    ValueTask SuspendAsync(Principal by, string instanceId, string? reason, CancellationToken ct);
    ValueTask ResumeAsync(Principal by, string instanceId, string? reason, CancellationToken ct);
    ValueTask<FlowRunStarted> RerunAsync(Principal by, string instanceId, bool fromLastCheckpoint, CancellationToken ct);
    ValueTask PublishEventAsync(Principal by, string topic, string? correlationKey, JsonElement payload, CancellationToken ct);
    ValueTask<ErasureReport> EraseInstanceAsync(Principal by, string instanceId, CancellationToken ct);
    ValueTask<ErasureReport> EraseTenantAsync(Principal by, CancellationToken ct);
}

public interface IContextPlane : IPlane
{
    IReadOnlyList<string> Bindings(WorkspaceId workspace);
    ValueTask<ContextCatalogue> GetCatalogueAsync(Principal by, string binding, CancellationToken ct);
    ValueTask<IReadOnlyList<Finding>> ValidateTemplatesAsync(Principal by, string binding, IReadOnlyList<TemplateDocument> templates, CancellationToken ct);
    ValueTask<TemplateTestResult> TestTemplateAsync(Principal by, string binding, TemplateTestRequest request, CancellationToken ct);
    ValueTask<IReadOnlyList<TemplateIdentity>> PublishAsync(Principal by, string binding, ContextPlan plan, CancellationToken ct);
    ValueTask ActivateAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, ReapplyMode reapply, CancellationToken ct);
    ValueTask<CitationResult> AttributeCitationsAsync(Principal by, string binding, CitationRequest request, CancellationToken ct);
    ValueTask EnsureTenantAsync(Principal by, string binding, ContextLimits limits, CancellationToken ct);
    ValueTask<ErasureReport> EraseTenantAsync(Principal by, string binding, CancellationToken ct);
    ValueTask<ErasureReport> ForgetUserAsync(Principal by, string binding, string subject, CancellationToken ct);
    ValueTask<ForwardedResponse> ForwardAsync(Principal by, string binding, ForwardedRequest request, CancellationToken ct);   // method, path, query, headers and body as streams; no web framework type
}

public sealed record Versioned<T>(T Value, int Version);
public sealed record ComponentEvent(long? Sequence, string Type, DateTimeOffset At, JsonElement Payload) { public RunId? Run { get; init; } }
public sealed record PendingItem(string Id, PendingKind Kind, RunId Run, string Component)   // Kind: ToolApproval, StepApproval, Question
{
    public string? NodeId { get; init; }  public JsonElement Request { get; init; }  public IReadOnlyList<string> Assignees { get; init; } = [];
    public DateTimeOffset RaisedAt { get; init; }  public DateTimeOffset? ExpiresAt { get; init; }  public string? OnExpiry { get; init; }  public string? Policy { get; init; }
}
```

The DTOs (`ModelSettings`, `AgentTenantSettings`, `ApprovalPolicyDto` and the others) are Studio's own records. They mirror the fields of the components' types that Studio uses and nothing more, so that a module never sees a component's type. L06, section 3, gives each mapping.

## 8. Extension points

```csharp
namespace Prism.Studio.Extensions;

public interface IToolSource                                              // runtime pack; a design part registers the sources too (T12.3)
{
    string Kind { get; }
    JsonElement SettingsSchema { get; }
    ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct);
    ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct);
    IReadOnlyList<string> Check(ToolPlan tool) => [];                     // faults beyond the settings' schema; the catalogue refuses them (T8.2)
    IReadOnlyList<BuiltinTool> BuiltIns => [];                            // ready-made tools the catalogue seeds for each workspace (T8.2)
}
public sealed record ToolActivation(WorkspaceId Workspace, IServiceProvider Services)
{
    public RunId? Run { get; init; }  public string? Agent { get; init; }
    public Func<string, CancellationToken, ValueTask<string>>? ReadCredential { get; init; }
}

public interface IGuardrailFactory                                        // runtime pack
{
    string Id { get; }
    string DisplayName { get; }
    JsonElement SettingsSchema { get; }
    IReadOnlyList<string> Stages { get; }                                 // "input", "toolCall", "output"
    object Create(JsonElement settings, GuardrailActivation activation);  // an IInputGuardrail, IToolCallGuardrail or IOutputGuardrail of Prism-Agents
}
public sealed record GuardrailActivation(WorkspaceId Workspace, IServiceProvider Services)
{
    public RunId? Run { get; init; }
    public string? Id { get; init; }                                      // <id>@<hash prefix>, so that an audit record names the exact settings
    public string OnFinding { get; init; } = "block";                     // block, change or escalate
    public JsonElement? OutputSchema { get; init; }                       // the agent's declared output, for a guardrail that checks against it
}

public interface IChatChannel { /* moved from PrismRag.Abstractions.Channels, unchanged */ }

public interface ISolutionTemplateSource                                  // the gallery
{
    IReadOnlyList<SolutionTemplate> Templates { get; }
}
public sealed record SolutionTemplate(string Id, string Name, string Description)   // Id: lower case words joined by hyphens, at most 48
{
    public IReadOnlyList<string> Requires { get; init; } = [];            // capabilities, e.g. "context": a deployment without one does not list it
    public string Category { get; init; } = "general";                    // e.g. "agents", "teams", "knowledge"
    public required Func<Stream> OpenPackage { get; init; }               // a solution package, as POST /solutions/{solution}:export writes it
}

public interface IStudioPlugin                                            // one entry point for a package
{
    string Id { get; }
    void Register(StudioPluginBuilder builder);                           // AddToolSource, AddGuardrail, AddChannel, AddTemplates;
}                                                                         // AddNode and AddContainer from Prism.Studio.Nodes
```

A template is a solution package and nothing else: creating a solution from it is an import of the package, with a mapping asked in a short form (which model target for each the package names, which binding for each context binding), and its designs arrive as drafts. A package's model `default` is the workspace's default chat model. The package's manifest may carry an optional `gallery` section, `{"id", "category", "entry"}`: the template's identifier (the solution's slug when absent), its group, and the design whose kind and document the gallery's card shows (the first when absent); an export writes no such section. The gallery's sources are Studio's own six templates, the packages an operator names in `Prism:Studio:Gallery:Files` (a file, or a folder of `*.zip`; one that is not a solution's package is left out and logged), the extension packages' sources, and the workspace's own templates (L02 section 4). The first source to give an identifier keeps it. Studio's own templates carry no catalogue items: their tools are the built-in ones every workspace has, and their knowledge is a context layer of the solution.

`AddNode<T>` and `AddContainer<T>` are extension methods of `StudioPluginBuilder` in `Prism.Studio.Nodes`, where the node contracts live: `AddNode` registers a factory that carries its descriptor, which joins both the node catalogue and the runtime's factories; `AddContainer` registers a container's compiler. The host loads each assembly that `Prism:Studio:Plugins` names, by assembly name or by a path relative to the host's folder, and registers every public `IStudioPlugin` in it with a parameterless constructor, once and in every role; a name it cannot load stops the host, naming the key.

The conformance kit, the package `PrismAI.Studio.Extensions.Testing`, has an abstract xUnit test class for each extension point, which an extension's test project derives with a fixture: `TCK-NODE`, `TCK-TOOLSOURCE`, `TCK-GUARDRAIL`, `TCK-CHANNEL` and `TCK-TEMPLATE`. Studio's own node pack, tool sources, guardrails, chat platforms and templates pass the same classes. The kit references `PrismAI.Studio.Abstractions`, `PrismAI.Studio.Canvas` and `PrismAI.Studio.Nodes`, the packages an extension builds against, and no module; it may also reference `PrismAI.Agents.Abstractions`, whose guardrail interfaces `TCK-GUARDRAIL` checks against (an exception to rule 5 of design 01, section 3, for a test package). What each kit holds:

| Kit | Holds |
|---|---|
| `TCK-NODE` | The descriptor conforms to the catalogue's rules and a flow holding the valid configuration validates without an error; run in a flow, the node writes only the outputs it declares and takes a port it has; cancelled, it ends within 2 seconds; an effect goes through the ledger before and after with the run's idempotency key; no event carries a secret or more than the summary rule allows |
| `TCK-TOOLSOURCE` | The kind is one a plan can hold and the settings' schema is an object's; a tool it makes has the plan's name and description whatever its settings say; a test returns no secret and at most 2,000 characters of a body; a valid registration has no fault; each ready-made tool it offers is one it can make. It does not compare the function's parameter schema with the plan's, since the runtime presents the plan's parameters to the model whatever the function declares |
| `TCK-GUARDRAIL` | The identifier is one a plan can name, with a display name and an object's settings schema; each stage it names is `input`, `toolCall` or `output`, and what it makes for each is Prism-Agents' guardrail of that stage, answering to the identifier the activation gives; it lets an ordinary text through. A guardrail that needs a gateway's model to judge, such as `topic.allow`, is outside the kit |
| `TCK-CHANNEL` | The descriptor is well formed and the secret settings are named in its schema; a signed webhook message is delivered once and a forged one refused with `401`; a pushed message is delivered over a long-lived connection; a send reaches its conversation, an edit replaces it where the platform can, and a limited send is a throttled failure with its wait; settings without their secrets are invalid, naming each |
| `TCK-TEMPLATE` | The identifier is one the gallery can hold, with a name and a description, requiring only capabilities a deployment can have; the package is a solution's package of the format Studio reads, whose designs read as the kinds the manifest says, holding no secret's value; it imports into an empty workspace and validates without an error |

## 9. Module contracts used across modules

| Contract | Module | Used by |
|---|---|---|
| `IWorkspaceContext` (`Current`, `Principal`, `Role`) | Workspaces | Every module |
| `IPermissionService.CheckAsync(Principal, Permission, ResourceRef?)` | Workspaces | Every module |
| `IPolicyReader.GetAsync(WorkspaceId)` → `EffectivePolicy` | Workspaces | Catalogue, Publishing, Apps |
| `ICatalogueReader`: `GetNodeCatalogueAsync(kind)`, `ResolveToolAsync`, `ResolveSkillAsync`, `ResolveGuardrailAsync`, `ResolveSandboxAsync`, `ResolveSecretNameAsync` | Catalogue | Design, Publishing |
| `IDesignReader`: `GetDraftAsync`, `GetVersionAsync`, `ListDesignsAsync(solution)` | Design | Publishing, Apps, Operate |
| `IPublisher.PublishAsync(PublishCommand)` | Publishing | Design endpoints, Apps (test runs), the command line |
| `IAppRunner.StartAsync(...)` | Apps | Channels, schedules, webhooks, test runs |
| `IRunLinkReader` | Apps | Operate |
| Integration events: `studio.design.published`, `studio.app.live_changed`, `studio.workspace.policy_changed`, `studio.catalogue.changed`, `studio.workspace.created`, `studio.workspace.deleting` | Publisher's module | Through the outbox |
