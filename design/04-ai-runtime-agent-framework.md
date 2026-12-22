# 04 — AI Runtime on Microsoft Agent Framework

Prism-RAG builds no agent loop, graph engine, checkpoint mechanism or tool-calling protocol of its own. Those come from **Microsoft Agent Framework for .NET** and **`Microsoft.Extensions.AI`**. This document specifies the thin layer Prism-RAG adds (`PrismRag.AI` and the Models and Agents modules) and how product concepts map onto framework types.

Framework type and member names below were read from the framework source at tag `dotnet-1.16.0` and checked against an extracted public-API inventory of the 1.22.0 core packages (all types present; all public members present; the protected override points of the two provider base classes are confirmed in source only). The pinned version is 1.28.0. The probe of WP-0.6 has since compiled and run against it: every member in section 14 exists with the assumed shape, and three behaviours that the design had taken for granted are recorded at the end of that section.

## 1. Concept map

| Product or reference-runtime concept | Framework construct | Prism-RAG adds |
|---|---|---|
| Chat model, embedding model | `IChatClient`, `IEmbeddingGenerator<string, Embedding<float>>` | Model resolver and gateway pipeline (section 2) |
| Agent (model + instructions + tools) | `ChatClientAgent` created with `chatClient.AsAIAgent(ChatClientAgentOptions)` | Factory that builds agents from stored configuration |
| Agent middleware (before/after model, wrap model) | `AIAgentBuilder` (`agent.AsBuilder().Use(…).UseOpenTelemetry().UseLogging().Build()`), `IChatClient` middleware via `ChatClientBuilder` | Usage metering, citation post-processing, guard rails |
| Injected context (retrieved knowledge, memory) | `AIContextProvider` (`ProvideAIContextAsync`, `StoreAIContextAsync`) returning `AIContext { Instructions, Messages, Tools }` | `KnowledgeContextProvider`, `MemoryContextProvider` |
| Conversation history storage | `ChatHistoryProvider` (`ProvideChatHistoryAsync`, `StoreChatHistoryAsync`) | `ConversationHistoryProvider` over the Conversations store |
| Conversation state | `AgentSession` with `StateBag`; `CreateSessionAsync`, `SerializeSessionAsync`, `DeserializeSessionAsync` | Persistence of the serialized session per conversation or agent session |
| History summarisation, tool-output reduction | `CompactionProvider` with `SlidingWindowCompactionStrategy`, `SummarizationCompactionStrategy`, `ToolResultCompactionStrategy`, `TruncationCompactionStrategy`, `ContextWindowCompactionStrategy`, `PipelineCompactionStrategy` | Strategy selection from node settings and model context size |
| Planning / to-do list | `TodoProvider` | Enabled for agentic retrieval and deep-agent nodes |
| Skills (instructions + resources loaded on demand) | `AgentSkillsProvider` with `AgentSkillsSource` implementations | `FileManagerSkillsSource` over the skill spaces an Agent node names (`skillSpaces`), read through `ISkillSpaceReader`, which the Agents module implements over its index and the file manager; scripts run only through `ISandboxAccess` (WP-10.6) |
| Tool | `AITool` / `AIFunction` (`AIFunctionFactory.Create`) | Tool catalogue, credentials, SSRF-guarded HTTP |
| Tool approval | Approval-required functions and `ToolApprovalAgent`; in workflows the approval surfaces as a `RequestInfoEvent` | Persisted approval requests, UI and API to answer them |
| Sub-agent as a tool | `agent.AsAIFunction()` | Depth limit, per-agent budgets |
| Graph of steps | `WorkflowBuilder` → `Workflow`; steps are `Executor`s | Canvas compiler (section 5) |
| Conditional routing | `AddEdge<T>(source, target, condition)` | Switch and Categorize node compilation |
| Parallel branches and join | `AddFanOutEdge`, `AddFanInBarrierEdge` | Parallel node compilation |
| Nested graph | `workflow.BindAsExecutor(id)` | Loop and Iteration bodies |
| Shared run state | `IWorkflowContext.ReadStateAsync`, `QueueStateUpdateAsync` (scoped) | Variable store over state scopes |
| Step output, custom events | `IWorkflowContext.YieldOutputAsync`, `AddEventAsync(WorkflowEvent)` | Typed run events (section 7) |
| Pause for a human | `RequestPort.Create<TRequest,TResponse>(id)` → `RequestInfoEvent` → `StreamingRun.SendResponseAsync(ExternalResponse)` | Suspended-run lifecycle and resume API |
| Checkpoint and resume | `CheckpointManager.CreateJson(ICheckpointStore<JsonElement>)`, `InProcessExecution.RunStreamingAsync(workflow, input, checkpointManager, sessionId)`, `ResumeStreamingAsync(workflow, checkpointInfo, checkpointManager)` | `PostgresCheckpointStore`, run recovery service |
| Run event stream | `StreamingRun.WatchStreamAsync()` yielding `WorkflowStartedEvent`, `ExecutorInvokedEvent`, `ExecutorCompletedEvent`, `ExecutorFailedEvent`, `SuperStepStartedEvent`, `SuperStepCompletedEvent`, `AgentResponseUpdateEvent`, `RequestInfoEvent`, `WorkflowOutputEvent`, `WorkflowErrorEvent` | Projection to the public event contract and to `run_events` |
| Multi-agent patterns | `AgentWorkflowBuilder.BuildSequential`, `BuildConcurrent`, `CreateHandoffBuilderWith`, `CreateGroupChatBuilderWith`, `CreateMagenticBuilderWith` | Multi-agent node presets |
| Workflow exposed as an agent | `workflow.AsAIAgent(…)` | Published agents behind the OpenAI-compatible API and channels |
| Tracing | `UseOpenTelemetry()` on chat clients, agents and workflow builders | Source names, content-capture policy |
| Evaluation | Framework evaluation extensions with `Microsoft.Extensions.AI.Evaluation` | Evaluation harness (document 10) |
| Deterministic execution for tests | `InProcessExecution.Lockstep` | Used by all workflow tests |

Nothing in this table requires a preview package.

## 2. Model gateway

The Models module turns a model reference into a ready-to-use client. Every model call in the product goes through it.

```csharp
namespace PrismRag.Models.Contracts;

public interface IModelResolver
{
    // A null model takes the default for the capability (section 2.2).
    ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken ct = default);
    ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken ct = default);
    ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken ct = default);
    ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken ct = default);
    ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken ct = default);
    ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken ct = default);
    ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken ct = default);
    ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken ct = default);
    IModelResolver InWorkspace(WorkspaceId owningWorkspace);                              // a shared resource's owner (section 2.2)
}

public readonly record struct ModelRef(string Model, string Instance, string Provider);   // "model@instance@provider"
public sealed record ModelUse(string Feature, string? ResourceId)                         // for metering: "chat", "ingestion.embed", "enrichment.keywords", …
{
    public ModelCapabilities Requires { get; init; }                                      // beyond the kind of client, such as Vision
}

public sealed class ModelResolutionException : Exception { public Error Error { get; } } // a model.* code of ModelsErrorCodes
```

A reference is resolved in the workspace the work acts in. The resolver finds the instance, merges its models as the workspace sees them (FR-MOD-006), and refuses a model that is unknown (`model.instance_not_found`, `model.not_found`), disabled (`model.disabled`) or unable to do what is asked (`model.capability_missing`), including a model whose provider plugin implements no factory for the kind of client. A failure is thrown as `ModelResolutionException`, whose `Error` a request handler returns as its result. A client is for the operation at hand: a caller gets one per operation and need not keep it, and disposing it leaves the cached provider client open.

### 2.1 Client pipeline

The resolver asks the provider plugin for a raw client and wraps it. Order matters: outermost first.

```
caller
  → ModelGroupFailoverChatClient   only for a model group: ordered failover across its members, each below with its own pipeline
  → UsageMeteringChatClient        records tokens, latency, outcome per workspace / user / feature / resource / model
  → RedactionChatClient            optional IRedactor on outbound content
  → OpenTelemetry (framework)      generative-AI spans and metrics; content capture off by default
  → RateLimitingChatClient         per-instance token and request budgets; waits or fails fast per ModelUse.Lane
  → FunctionInvokingChatClient     framework tool loop, where tools are supplied
  → provider client                from the plugin; HTTP resilience pipeline on its HttpClient
```

| Concern | Design |
|---|---|
| Resilience | `Microsoft.Extensions.Http.Resilience` pipeline per provider instance, on the client the host's `IProviderHttpClientFactory` gives a plugin: concurrency limiter, total timeout, retry (exponential with jitter, honours `Retry-After`, retries only failures that arrive before the response, so never a stream once it has begun), circuit breaker, attempt timeout; options under `PrismRag:Models:Http`. `ProviderHealthTracker` keeps the breaker's state of each instance, shown at `GET /api/v1/system/providers` and by the `model-providers` health check, which is degraded, never unhealthy. The primary handler is the SSRF guard: it resolves the host once, refuses loopback, private, link-local, metadata and multicast addresses (and their IPv4-mapped forms) unless the host is in `AllowedHosts`, checks every connection a redirect makes, and connects to the address it checked. `ModelErrors` turns a port failure into `model.unavailable`, `model.rate_limited`, `model.timeout`, `model.auth_failed` or `model.bad_request` |
| Rate limits | Token buckets of requests and tokens a minute per instance, from the instance's settings (`requestsPerMinute`, `tokensPerMinute`, where its provider declares them) or the model's metadata. A call reserves its estimated prompt and its most output, and settles the reservation with the reported usage. `ModelUse.Lane` chooses how a call waits: an interactive call fails fast with `ThrottledPortException` and a time to try again beyond a short wait (`PrismRag:Models:Gateway:InteractiveMaxWait`, two seconds); a background call (ingestion, compilation) waits its turn |
| Model groups | A model group (FR-MOD-013) is an ordered list of a workspace's chat models, named `name@workspace@group` wherever a model reference is accepted (the provider `group` is reserved). The resolver gives each member that resolves its own pipeline, as its instance has its own limits, and `ModelGroupFailoverChatClient` asks them in order: it moves to the next on a transient failure (unavailable, rate-limited or timed out) before the first update of the answer, never after it, and never on a refused request or credential; when every member fails, the last failure is thrown. A member that does not resolve, such as one disabled since, is passed over. A member failed over from is recorded with the outcome `FailedOver`, the member that answered as any call. A group answers chats only: another kind of client asked for it is refused with `model.capability_missing`, and it may be the default chat or vision model. `DescribeAsync` describes a group by what all its usable members can do and the least of their context windows |
| Usage metering | One `UsageRecord` per call, with its outcome (succeeded, failed or cancelled), written through a bounded channel to `IUsageSink` in batches; it never blocks the call, and under sustained backpressure the oldest records are dropped and counted (`prismrag.models.usage.dropped`) |
| Order | The metering decorator is made for each call, as it carries the call's use; the decorators beneath it are built once per cached provider client, lane, content choice and presence of tools. Redaction comes before telemetry, so that a span that records content records what was sent |
| Token counting | `Microsoft.ML.Tokenizers` by `ModelDescriptor.TokenizerId`; fallback tokenizer with a documented safety margin of 10 % |
| Playground | `POST /api/v1/models/chat`, `POST /api/v1/models/embed` and `POST /api/v1/models/rerank` (FR-MOD-018) go through the resolver like any use, under the feature `playground`; the web client's transcription and synthesis tabs use the speech routes with the model named. The chat answer is streamed with the names of the chat events (product 05 section 4.1), with ids and `schemaVersion`; it is neither resumed nor sent heartbeats, as an interactive generation stops when its client goes (design 07 section 1.4). A failure before the first update is a problem document, one after it an `error` event |
| Caching | Opt-in distributed response cache keyed by model, messages and options, used only for deterministic background calls (enrichment, compilation) with temperature 0 |
| Reasoning content | Reasoning parts (`TextReasoningContent`) are kept separate from answer text in streaming and storage; providers that inline reasoning tags are normalised by the plugin, with `ReasoningNormalizer` of the plugin SDK |
| Structured output | `ChatResponseFormat.ForJsonSchema` and the typed `GetResponseAsync<T>` helpers; a repair pass re-prompts once on invalid JSON |
| Client lifetime | Provider clients are cached per (workspace, instance id, model, credential version, kind of client), with a sliding expiry of 30 minutes. The credential version rises with every change a client is made from (endpoint, region, settings, credential), so a resolution never gets a client of an older configuration, and asking for a newer version drops the older clients at once. `ProviderInstanceChanged` frees an instance's clients in the host that receives it, and a dropped client is disposed |
| Embeddings | Same pipeline shape: metering → telemetry → rate limiting → batching (token-aware) → provider generator. Batching keeps to the model's inputs and tokens a request (`maxInputsPerRequest`, `maxTokensPerRequest` in its metadata; 128 and 100,000 otherwise), keeps the order, runs a few batches at once, and sends an input too long for a request alone, flagged. An embedding cache keyed by (model, dimensions, SHA-256 of text) sits in the Ingestion module |

### 2.2 Model selection rules

1. A feature uses the model named on its resource (assistant, node, dataset, memory).
2. If none is named, the workspace default for the capability applies; if none is set, the platform default (`PrismRag:Models:PlatformDefaults`); otherwise the operation fails with `model.not_configured`. A use that needs vision takes the default vision model.
3. A shared resource resolves models in the **owning** workspace, so members need no provider configuration of their own (FR-AGT-007). A resource is shared only inside its workspace (document 02, section 7), so the owning workspace is the one the work acts in; code that acts on a resource outside any workspace scope, such as a job or a scheduler, binds the resolver to the owner with `InWorkspace`. The binding never crosses workspaces: it opens the owner's scope, which fails while another workspace's scope is open.
4. Capability mismatches (for example a non-vision model for image input) are rejected at configuration time and again at run time.

## 3. Agents

### 3.1 Building an agent

`AgentFactory` in `PrismRag.AI` creates framework agents from stored configuration. It is the only place that calls `AsAIAgent`.

| Input | Maps to |
|---|---|
| Model reference and generation parameters | `IChatClient` from the gateway; `ChatClientAgentOptions.ChatOptions` (temperature, top-p, penalties, max output tokens, response format) |
| System prompt | `ChatOptions.Instructions`, after variable substitution |
| Tools (catalogue tools, MCP tools, sub-agents) | `ChatOptions.Tools` |
| Knowledge and memory | `ChatClientAgentOptions.AIContextProviders` |
| History | `ChatClientAgentOptions.ChatHistoryProvider` |
| Message window, long-context policy | A `CompactionProvider` appended to the context providers |
| Maximum reflection rounds | Iteration cap on the function-invocation client |
| Telemetry, usage, citations, guard rails | `agent.AsBuilder().UseOpenTelemetry(sourceName).Use(…).Build()` |

### 3.2 Context providers supplied by Prism-RAG

| Provider | `ProvideAIContextAsync` | `StoreAIContextAsync` | Used by |
|---|---|---|---|
| `KnowledgeContextProvider` | Runs the retrieval pipeline for the current user message (with history for rewriting), fits passages into the token budget, and returns them as a delimited, numbered context message plus citation instructions | Records which passages were supplied on the run so that citations can be validated | Chat assistants (Naive mode), Agent nodes with attached datasets |
| `MemoryContextProvider` | Searches the configured memories for the current message and returns matching items | Queues the exchange for raw storage and background extraction | Agent nodes with memory |
| `AttachmentContextProvider` | Supplies parsed text of files attached to the conversation, within a budget | — | Chat and agent runs with uploads |
| `VariableContextProvider` | Supplies the system prompt with its variables resolved and the knowledge at `{knowledge}`; a required variable left out is refused before the model is called | — | Assistants with prompt variables |

Framework providers used unchanged: `CompactionProvider`, `TodoProvider`, `AgentSkillsProvider`.

In Naive mode the completion service retrieves through `KnowledgeContextProvider.RetrieveAsync` before the run, so that an empty result can stop early (FR-CHAT-005) and the knowledge can take the place of `{knowledge}` in the system prompt. `VariableContextProvider` places it there, and `KnowledgeContextProvider` then adds it nowhere else. A run that was not prepared, such as an agent node's, retrieves when it is invoked and is given the knowledge after the instructions. Each provider has a state key of its own, which the framework requires.

The framework's own `TextSearchProvider` covers the simple "search then inject" case. Prism-RAG implements `KnowledgeContextProvider` instead because it must carry positions and scores through to structured citations, apply per-assistant retrieval settings and token budgets, and emit retrieval events; its options mirror `TextSearchProviderOptions` where they overlap (search time *before invoke* or *on demand as a tool*).

### 3.3 Sessions and history

| Product object | Persistence |
|---|---|
| Conversation with a chat assistant | Messages are rows in the Conversations store. `ConversationHistoryProvider` reads the most recent messages within the history budget and appends new ones. The serialized `AgentSession` (provider state only) is stored with the conversation. |
| Agent session | Messages plus conversation variables; the serialized session of each agent node is stored with the agent session. The Agents module keeps them and offers them to agent nodes as `IAgentSessionStore` (history, session state). A run's input carries the session's recent history within a rough budget (`sys.history`), its turns and its variables (`AgentRunInput`); a conversation variable a run sets is written to the run's events (`ConversationVariableSetEvent`, never a public event), from which the session takes it when the run ends, with the run's content as its next message. |
| Agent run | A workflow run with its own checkpoint lineage; references the session it belongs to. Its trace is read from its events: each node's start, end, port, tokens and failure, with summaries of its resolved inputs and its outputs that `node.completed` carries for the trace only (secret values redacted, cut to 2,000 characters). A node is run alone (FR-AGT-042) in a canvas that starts at the run service's hidden `debug.seed` node, which writes the values the node reads; such a canvas needs no Begin, and its references may name what it does not hold. |

History is always loaded from Prism-RAG storage, never from provider-side conversation storage, so behaviour is identical across providers.

### 3.4 Compaction policy

Selected per agent from node settings and the model's context window:

| Setting | Strategy |
|---|---|
| Message window size *N* | `SlidingWindowCompactionStrategy` keeping the last *N* turns |
| Automatic (default for Agent nodes with tools) | `PipelineCompactionStrategy`: reduce tool results → summarise oldest turns → sliding window → truncate, triggered at 80 % of the context window |
| Off | None; a request that exceeds the window, counted with the model's token counter, fails with `agent.context_exceeded` (`ContextWindowGuard`) |

## 4. Canvas definition language

Agents and custom ingestion pipelines are stored as a versioned JSON document. The same schema, validator and compiler serve both; the node catalogue differs by `kind`.

```jsonc
{
  "schemaVersion": "1.0",
  "kind": "agent",                                   // "agent" | "pipeline"
  "variables": {
    "conversation": [ { "key": "tier", "type": "string", "default": "standard" } ],
    "environment":  [ { "key": "ORDER_API_KEY", "secret": true } ]
  },
  "nodes": [
    { "id": "begin",  "type": "begin",      "config": { "mode": "conversational", "greeting": "Hi! How can I help?", "inputs": [] } },
    { "id": "route",  "type": "categorize", "config": { "query": "{{sys.query}}", "model": null,
        "categories": [ { "name": "product", "description": "Features and setup", "examples": ["How do I reset model A?"] },
                        { "name": "order",   "description": "Order status" } ], "default": "product" } },
    { "id": "kb",     "type": "retrieval",  "config": { "query": "{{sys.query}}", "source": "datasets", "datasets": ["…"], "topN": 8 } },
    { "id": "answer", "type": "agent",      "config": { "model": null, "system": "You are a support assistant.",
        "user": "Question: {{sys.query}}\nReference: {{kb.formalized_content}}", "tools": [], "citations": true } },
    { "id": "order",  "type": "http",       "config": { "method": "GET", "url": "https://orders.example/api/{{sys.query}}",
        "headers": { "Authorization": "Bearer {{env.ORDER_API_KEY}}" }, "onError": { "action": "branch" } } },
    { "id": "reply",  "type": "message",    "config": { "content": "{{answer.content}}" } }
  ],
  "edges": [
    { "from": "begin",  "to": "route" },
    { "from": "route",  "port": "product", "to": "kb" },
    { "from": "route",  "port": "order",   "to": "order" },
    { "from": "kb",     "to": "answer" },
    { "from": "answer", "to": "reply" }
  ],
  "layout": { "begin": { "x": 0, "y": 0 } }           // presentation only; ignored by the compiler
}
```

| Element | Rule |
|---|---|
| `schemaVersion` | Major.minor. Importers upgrade older documents step by step (NFR-COMP-002). |
| Node `id` | Unique within the document; stable across edits so that checkpoints and logs stay meaningful. |
| Node `type` | A `NodeDescriptor.TypeId` from the catalogue. Unknown types fail validation, naming the missing plugin. |
| Node `config` | Validated against the descriptor's JSON Schema, then by the factory's `Validate`. |
| Edge `port` | A named output port of the source node (cases of Switch, categories of Categorize, `error`, `default`). Absent means the single default port. A type's ports are those its descriptor declares and, when it names a configuration property in `ConfiguredOutputs`, the `name` of each item of that array. |
| Node `type` | Found in the catalogue by the type and the canvas's kind: a type has one factory, or two, one of the Agent category for agent canvases and one of the Ingestion category for pipelines. Begin is the one type with two: the agent Begin of the plugin `nodes.builtin` and the Ingestion module's. |
| Containers | Loop, Iteration and Parallel nodes hold a nested `{ nodes, edges }` body. |
| References | In an agent canvas, `{{scope.path}}` with scopes `sys`, `conv`, `env`, `loop`, `item`, or a node id. Paths use dot and index access. A value that is one reference alone takes the referenced value with its type; references among text are rendered into it. References are checked at validation (`ReferenceValidator`): the node, variable or output exists (a node type declares its outputs in `NodeDescriptor.OutputValues`), the node read is upstream of the reader, `loop` and `item` are used only inside their container's body (whose type declares `BodyScope` and `BodyValues`), and a whole reference has a type the field's schema accepts. The schema check leaves a whole reference to these checks. A node id may not be the name of a scope. |
| Templates | Every text value of an agent node's configuration is read as a Liquid template (a pipeline stage's settings are its own, and its prompts keep placeholders of their own), rendered by `Fluid.Core` (`TemplateRenderer`): the model is plain JSON, so no host object is reachable; only an allow-list of text, list and number filters exists; the tags that read files (`include`, `render`) are refused; output, steps, list sizes and time are capped. A value is rendered as text and never parsed again, so a template in a variable's value is inert. `{% raw %}` escapes braces. |
| Error policy | `onError` in a node's configuration: `{ retries, delayMs, action: fail \| default \| branch, default }` (FR-AGT-047). `branch` sends the node out of its `error` port with `{ error: { code, message, attempts } }` as its outputs; an edge may leave the `error` port only of a node whose policy branches. The policy is not part of the node type's schema. |
| Resources | A field of a node type's schema that names a model, a dataset, a tool or a credential carries `"x-prismrag-resource": "model"`, `"dataset"`, `"tool"` or `"credential"`; its value is a reference (`model@instance@provider`, a dataset id, a tool's name, a credential's name) or an array of them. The checklist checks each one through `ICanvasResourceChecker`, which the Agents module implements, and an export names each one: a dataset by its name in place of its id, so that an import maps it to a dataset of the same name the importer may read (FR-AGT-005). |
| Secrets | Never stored in the document. `env` entries marked secret hold a reference to a tool credential. Exports contain names only. Their values are resolved by `IEnvironmentVariableSource` each time an execution of a run compiles its canvas, and are kept in memory (`RunActivationContext`); every value a node writes and every failure message is redacted of them before it reaches the state, a checkpoint or an event. |

**Validation checklist** (returned to the editor as a list of `{ nodeId, severity, code, message }`): exactly one Begin; every node reachable from Begin; no dangling ports; references resolve and types match; cycles only through Loop bodies; required models, datasets, tools and credentials exist and are accessible; pipeline cardinality rules (FR-ING-020); container bodies have one entry.

## 5. Compiling a canvas to a workflow

`CanvasCompiler` turns a validated document into a framework `Workflow`. Compilation is pure and deterministic: the same document yields the same graph, so a checkpoint taken from one process can be resumed in another.

```mermaid
flowchart LR
    DOC[Canvas document] --> VAL[Validate]
    VAL --> PLAN[Build plan\nnodes → factories,\nedges → routes]
    PLAN --> EXE[Create executors\nIWorkflowNodeFactory.CreateExecutor]
    EXE --> WB[WorkflowBuilder\nAddEdge / AddFanOutEdge /\nAddFanInBarrierEdge / BindAsExecutor]
    WB --> WF[Workflow]
    WF --> CACHE[(Compiled-workflow cache\nkey: definition hash)]
```

### 5.1 Messages and state

Nodes do not pass their payloads along edges. An edge carries a small **activation message**; data lives in workflow state. This keeps edges uniform, lets any later node read any earlier output, and keeps checkpoints small.

| Item | Representation |
|---|---|
| Activation | `NodeActivation(string FromNodeId, string Port, int Step)` sent with `IWorkflowContext.SendMessageAsync` |
| Node outputs | State scope `nodes`, key = node id, value = a JSON object of named outputs |
| Conversation and loop variables | State scopes `conv` and `loop:<nodeId>` |
| System values | State scope `sys` (query, user, files, history handle) |
| Large values | Stored in the blob store; state holds a handle (`BlobRef`) — never more than 64 KiB inline |

`VariableStore` wraps `ReadStateAsync` / `QueueStateUpdateAsync`; `ReferenceResolver` resolves `{{…}}` references over it. Every value is kept in an envelope, inline up to 64 KiB and otherwise in the blob store under the run (`ws/{workspace}/run/{run}/variables/{sha256}.json`), the envelope holding the key and hash, which a read checks. Because state updates are applied at superstep boundaries, the nodes of one superstep see one snapshot; the node that wrote a value sees it at once. A compiled node learns its run and its place in the canvas (the loop and iteration that hold it) from the compiler, through its services: `RunActivationContext` and `CanvasNodePlacement`, so `IWorkflowSource.BuildAsync` names the run it builds for.

### 5.2 Node base class

All node executors derive from `NodeExecutor`, which wraps the framework's `Executor` handling of `NodeActivation`:

1. Check the run's step, time and token limits; fail the run with a specific error when exceeded.
2. Emit `NodeStartedEvent`.
3. Under its error policy (`ErrorPolicyExecutor`: retries with delay; then fail, default output, or error port), resolve the node's configuration from the variable store and run its `ExecuteAsync(NodeExecution)`, which is given the activation, the context, the variables, the resolved inputs and the attempt, and returns the port and the outputs. A failure to resolve an input is the node's failure (`node.input`).
4. Write the outputs to the `nodes` scope, redacted of secret values; emit `NodeCompletedEvent`, or `NodeFailedEvent` with duration (with `Handled` set when the policy chose a port in its place); a failure whose message held a secret is rethrown as `NodeFailedException` with the message redacted.
5. Send `NodeActivation` on the chosen output port.

Handlers are declared with the framework's `[MessageHandler]` attribute on partial executor classes, so routing code is produced by the `Microsoft.Agents.AI.Workflows.Generators` source generator rather than reflection.

### 5.3 Node-to-construct mapping

An edge carries the activation and is taken when the activation's port is its port; a node that can only finish on its default port (its edges all leave it, its type declares no other port and its policy does not branch) gets plain edges. A container node is compiled by the `IContainerNodeCompiler` of its type: it is given the node's own executor and may bind the body into the same graph (`BindBody`, for Loop and Parallel) or compile it as a workflow of its own (`CompileBody`, for Iteration), and returns where the container's incoming edges enter and its outgoing edges leave. A body has exactly one entry, the node no edge of the body enters, except a Parallel's, whose entries are its branches (`IContainerNodeCompiler.HasBranches`); a cycle is allowed only inside a Loop body. The settings a container reads inside its body (`BodySettings`: a Loop's `until`, the `outputs` of an Iteration or a Parallel) are checked as the body's references, and the container's own executor does not resolve them. A port a container uses inside itself has a colon (`CanvasEdge.IsContainerPort`), and an activation on it does not end a body.

| Node | Compilation |
|---|---|
| **Begin** | The workflow's start executor. Validates the input against the declared form and seeds the `sys` and `conv` scopes. |
| **Agent** | `AgentNodeExecutor` builds a `ChatClientAgent` through `AgentFactory`, calls `RunStreamingAsync`, forwards each `AgentResponseUpdate` as a content, reasoning or tool event, and writes `content` and `structured`. |
| **Retrieval** | `RetrievalNodeExecutor` calls `IRetrievalService`; writes `formalized_content` and `results`. |
| **Message** | Renders the template, streams it as content events, attaches files, optionally queues a memory write. |
| **Await response** | A `RequestPort.Create<InputRequest, InputResponse>("await:<nodeId>")` bound with `BindAsExecutor`, between a pre-executor that builds the request and a post-executor that writes the reply to state. |
| **Switch** | One executor evaluating cases in order; one conditional edge per case (`AddEdge<NodeActivation>(src, dst, a => a.Port == "<case>")`) plus the default. |
| **Categorize** | `CategorizeNodeExecutor` asks the model for a category with structured output (or scores categories with a decision model), then routes like Switch. |
| **Parallel** | An edge from the node to each branch's entry; from each branch's last nodes to a join executor that counts branches, not messages, since a branch may end in more than one node of which only one runs. When every branch is done the join writes the node's `outputs`; a branch that ended on its error port applies the Parallel's own error policy. |
| **Loop** | The body is compiled into the same graph. The loop-head executor (the node's own) initialises the loop variables and `index`; a loop-tail executor that every last node of the body leads to evaluates `until` and the maximum count (1–100), and sends the activation either back to the body's entry (conditional edge on the port `loop:next`) or onward with the loop's variables and `count` written. |
| **Iteration** | The body is compiled into a separate `Workflow` by the run service, from the version `<definitionHash>:<containerId>` (`ItemBodies`, `CanvasCompiler.CompileItemBody`): `ItemInputExecutor` seeds the parent's system and conversation variables and node outputs, which the child's input carries, and the item (`{{item}}`); `ItemOutputExecutor` yields the node's `outputs` once the body ends. The node's executor starts one **child run** per item with bounded concurrency. Child run ids are derived from the parent run id and item index, so a resumed parent re-attaches to finished children instead of repeating them. Outputs are collected in input order. A conversation variable a body sets stays in its child run. |
| **Code** | Calls `ICodeSandbox.ExecuteAsync` with declared inputs; maps the result to declared outputs. |
| **HTTP request** | SSRF-guarded `HttpClient` with the node's timeout and retry policy. |
| **Execute SQL** | Read-only connection through a database driver plugin; row and time limits. |
| **Text, data, list, variable nodes** | Pure functions over the variable store. |
| **Document generator** | Renders to the requested format, stores the file, emits an attachment event. |
| **Tool node** | Invokes one `AIFunction` from the catalogue with templated arguments. |
| **Multi-agent presets** | Built with `AgentWorkflowBuilder` (sequential, concurrent, hand-off, group chat, Magentic) and bound as a sub-workflow with `BindAsExecutor`. |

### 5.4 Pipelines

Ingestion pipelines use the same compiler with the pipeline node catalogue (Begin, Parser, Token chunker, Title chunker, Transformer, Compiler, Indexer). Their executors exchange **handles** to stage results held in the blob store, and each stage is idempotent, as specified in document 05.

## 6. Running, suspending and resuming

`WorkflowRunService` in `PrismRag.AI` is the single entry point for executing compiled workflows — agent runs, pipeline runs and compilation runs alike.

Execution itself sits behind a port, `IWorkflowHost` (ADR-028). Sections 6.2 to 6.5 describe the built-in host, `workflowhost.inprocess`; section 6.7 says what belongs to the service and what to a host, and how Prism Workflow fits the port.

```csharp
public interface IWorkflowRunService
{
    IAsyncEnumerable<RunEvent> StartAsync(RunRequest request, CancellationToken ct);          // interactive: streams to the caller
    Task<RunId> StartDetachedAsync(RunRequest request, CancellationToken ct);                 // enqueued for a worker
    IAsyncEnumerable<RunEvent> ResumeAsync(RunId run, ExternalReply reply, CancellationToken ct);
    IAsyncEnumerable<RunEvent> ObserveAsync(RunId run, long afterSequence, CancellationToken ct);   // replay persisted events, then follow live
    Task CancelAsync(RunId run, CancellationToken ct);
}
```

### 6.1 Lifecycle

```mermaid
stateDiagram-v2
    [*] --> Queued: start detached
    [*] --> Running: start interactive
    Queued --> Running: worker leases run
    Running --> Suspended: RequestInfoEvent (input or approval)
    Suspended --> Running: reply received
    Running --> Succeeded: workflow output, no pending requests
    Running --> Failed: unhandled node failure or limit exceeded
    Running --> Cancelled: cancel requested
    Running --> Running: host lost → recovered from last checkpoint
    Suspended --> Cancelled: cancel requested
    Suspended --> Expired: optional suspension time limit
    Succeeded --> [*]
    Failed --> [*]
    Cancelled --> [*]
    Expired --> [*]
```

### 6.2 Execution

1. Load the definition version, from the `IRunDefinitionSource` of the run's kind, check its definition hash against the one the run was started with, resolve its environment's values through `IEnvironmentVariableSource`, and compile it with `CanvasCompiler.CompileForRun`, handing every node the run and those values in memory (`RunActivationContext`). A framework workflow is owned by one run at a time, so every execution segment compiles its own, and execution takes no workflow from the compiled-workflow cache. A canvas compiled for a run starts with `RunInputExecutor`, which takes the run's input as JSON, keeps it in the workflow state (scope `run`, key `input`) and activates Begin.
2. Create the run row (`Running`) and a checkpoint manager: `CheckpointManager.CreateJson(postgresCheckpointStore)`.
3. Call `InProcessExecution.RunStreamingAsync(workflow, input, checkpointManager, sessionId: runId)`.
4. Consume `WatchStreamAsync()`. Each framework event is projected to a `RunEvent`, appended to `run_events` with a sequence number, and offered to live subscribers.
5. Heartbeat the run lease while executing.
6. On `RequestInfoEvent`: persist a pending request (run, request id, port id, payload), mark the run `Suspended`, emit `input.requested` or `approval.requested` and `run.suspended`, and end the execution. No process holds the run. A node asks through a request port the compiler binds for each kind its type declares (`NodeDescriptor.RequestPorts`; `<kind>:<nodeId>`, kinds `input` and `approval`): `NodeExecution.AskAsync` keeps where the node stood in the state (scope `ask`) and sends its question to the port; the reply comes back to the node's `ResumeAsync`, after which it finishes as it would have.
7. On completion: persist outputs and usage, mark `Succeeded`, publish `RunCompleted` through the outbox.

### 6.3 Resume

1. Validate the reply against the pending request (`ReplyRules`: an approval takes `{ approved, reason? }`, an input that carries a form schema must meet it); a reply of the wrong shape is refused with `RunReplyRejectedException` and the run stays suspended. Mark it answered (idempotent on request id).
2. Recompile the same definition version; obtain the latest `CheckpointInfo` with `CheckpointManager.GetLatestCheckpointAsync(runId)`.
3. `InProcessExecution.ResumeStreamingAsync(workflow, checkpointInfo, checkpointManager)`, then `StreamingRun.SendResponseAsync(ExternalResponse)`.
4. Continue as in 6.2 from step 4.

### 6.4 Recovery after host loss

The `runs` worker role scans for runs in `Running` whose lease expired. For each, it acquires the lease and resumes from the latest checkpoint. Work since that checkpoint is repeated, so node effects must be idempotent or guarded:

| Effect | Guard |
|---|---|
| Model call | Repeated; cost only |
| Tool with side effects | An idempotency key (run id, node id, step, call index; `NodeExecution.IdempotencyKey`) is passed to tools that accept one; otherwise the node's descriptor marks it non-repeatable (`NodeDescriptor.Repeatable`): the node records the effect's key in `run_effects` before it acts (`BeginEffectAsync`), and a node that finds its key there after a recovery asks for confirmation through an approval request instead of repeating |
| Message to the user | De-duplicated by event sequence on the client; persisted messages keyed by (run id, node id, step) |
| Memory write, document creation | Upsert by deterministic key |

A replica whose process is asked to stop (scale-in, a rolling update) does not leave its runs to wait for their leases: before the process's services are disposed it takes no more runs, stops its executions, which rest at their latest checkpoint, stores nothing more of them (a call that fails because the stopping host disposes its client fails for the stop, not for the run), and, once they have ended within the shutdown window, releases their leases and notifies the replicas, so that one with the `runs` role resumes them at once as above (NFR-AVAIL-005; document 07, section 9).

### 6.5 Checkpoint store

`PostgresCheckpointStore : ICheckpointStore<JsonElement>` implements `CreateCheckpointAsync(sessionId, value, parent)`, `RetrieveCheckpointAsync(sessionId, key)` and `RetrieveIndexAsync(sessionId, withParent)` over the `workflow_checkpoints` table (document 02, section 4.8).

- The stored value is wrapped in an envelope `{ format, frameworkVersion, definitionHash, compressed, version, payloadSha256 }` so that upgrades can detect and migrate older checkpoints (NFR-COMP-003). `CheckpointEnvelopeMigrator` reads version 1 (WP-3.6, without version or hash) and version 2, checks the payload's hash, and refuses another format or a later version with `CheckpointFormatException` (`checkpoint.format_unsupported`, `checkpoint.corrupt`).
- Payloads are compressed with Brotli and capped (default 4 MiB, `PrismRag:Runs:Checkpoints`); exceeding the cap fails the run with guidance, since state should hold handles, not data.
- The latest checkpoint of a run is the last one made, by the identity column `position`.
- Retention: all checkpoints while a run is active; after completion only the last is kept for the run-history retention period.

### 6.6 Limits and cancellation

| Limit | Default | Enforcement |
|---|---|---|
| Steps per run | 500 | Every node the run starts is a step, a node reached by several paths once for each start: a counter in the run's state (scope `steps`, one key per executor, as two executors may not write one key in a superstep), checked by `NodeExecutor` before each start, with the workflow's `RunStepCounter` adding the starts of the superstep under way, so that nodes starting together never pass the limit; the count is checkpointed, so it holds across resumes and replicas; a start past the limit fails the run with `run.step_limit` (owner decision D19, 2026-12-12) |
| Wall time per execution segment | 30 min | Linked cancellation token on the host's clock; the run fails with `run.time_limit` (`SegmentTimeLimit` of the built-in host) |
| Model tokens per run | Unlimited unless set | A node reports its usage in `NodeResult.Usage`; `NodeExecutor` adds it to its executor's tokens in the run's state (scope `usage`, one key per executor, as two model nodes that end in one superstep may not write one key; D-R1-60), the run's total being their sum with the run-wide `run`/`usage` of an earlier build's checkpoint, and fails the run with `run.token_limit` once past the limit; nodes that end in the same superstep do not see each other's tokens, the next node does; the run's row keeps the total |
| Sub-agent depth | 3 | `RunActivationContext.Depth`, from the run's row (`depth`); `IChildRunCoordinator` refuses children past `RunLimits.MaximumDepth` with `run.depth_limit` |
| Iteration concurrency | Node setting, capped by host setting | Semaphore in `IterationNodeExecutor` |
| Concurrent runs per workspace | Unlimited unless set (`PrismRag:Runs:MaximumConcurrentRunsPerWorkspace`) | `IRunAdmission` before a run is created: the workspace's queued and running runs, child runs not counted, and every `IRunQuota` (the Agents module's, which asks the quota service of WP-9.3 for the workspace's concurrent runs and tokens); a refusal is `RunAdmissionException` (`run.concurrency_limit`, or `quota.exceeded` for a quota: WP-9.3) |
| Suspension | For ever unless set (`PrismRag:Runs:SuspensionLimit`) | `SuspensionExpiryJob` on the `runs` role ends a run suspended past the limit through `IWorkflowHost.ExpireAsync`, which stores `run.expired` |

The limits are the settings `PrismRag:Runs:Limits` (`RunLimits`). Child runs (Iteration, sub-agents) are started through `IChildRunCoordinator`: a child's run id is derived from the parent's, the node's and its index, so that a parent recovered or resumed re-attaches to children that exist and to the results of those that finished; children run detached with bounded concurrency, come back in input order, fail the parent or are collected by the node's policy, and are cancelled with it.

Cancellation calls `StreamingRun.CancelRunAsync()` and cancels the linked token; in-flight model and tool calls observe it. A cancelled run keeps its events and partial outputs.

### 6.7 The workflow host port

`IWorkflowHost` (document 03, section 7.7) is the boundary between what a run means to the product and what keeps it alive.

| Concern | `WorkflowRunService` (always) | A workflow host |
|---|---|---|
| Which workflow | Resolves the definition version, compiles it, caches it; implements `IWorkflowSource` | Stores a `WorkflowRef` with the run and asks the source for the graph at every start, resume and recovery |
| Admission | Quotas and concurrent-run limits before a start | — |
| The run as a resource | The `runs` row: workspace, kind, definition, session, status, usage, outputs. A projection, written from `IHostRunObserver` | The execution state: where the run stands, who holds it, what it waits for. Authoritative |
| Execution | — | Runs supersteps, in this process for an interactive start, on a replica with the `runs` role otherwise |
| Leases and recovery | — | One replica per run; a run whose replica died is taken over from its last checkpoint |
| Checkpoints | Registers `PostgresCheckpointStore` (section 6.5) in the container | Uses the registered `ICheckpointStore<JsonElement>` and no other |
| Event history | Projects host events to public run events (section 7) when they are read | Stores every event with a gap-free sequence before delivering it; replays and follows. The built-in host's replicas wake one another's observers with PostgreSQL notifications on channel `prismrag_runs`, sent in the transaction that stores an event and when a run comes to rest, and observers read again at an interval besides |
| Requests and approvals | Validates a reply against what the node asked for | Keeps pending requests; a reply resumes the run on any replica |
| Limits | Steps, time and tokens, enforced by `NodeExecutor` inside the workflow | Stops an execution segment whose token was cancelled |
| Child runs | Deterministic child run ids; starts and awaits them through the host | Treats a child as any other run |
| Completion | Publishes `RunCompleted` through the outbox, from `IHostRunObserver` | Calls the observer, at least once, whenever a run comes to rest and is still at that rest when the host tells it |

**Host events.** A host stores events in a form that survives a process: a kind, the executor it concerns, and a JSON payload.

| Kind | From the framework's | Becomes (section 7) |
|---|---|---|
| `run.started` | `WorkflowStartedEvent` | `run.started` |
| `superstep.started`, `superstep.completed`, `executor.invoked`, `executor.completed` | The events of the same names | Not public; the run timeline |
| `executor.failed`, `run.failed` | `ExecutorFailedEvent`, `WorkflowErrorEvent` | `run.failed` unless a node policy handled it |
| `agent.update` | `AgentResponseUpdateEvent` | `content.delta`, `reasoning.delta`, `tool.started`, `tool.completed` |
| `request` | `RequestInfoEvent` | `input.requested` or `approval.requested`, and `run.suspended` |
| `custom` (with a type name) | Any other `WorkflowEvent`, among them the node events and the attachment event of `NodeExecutor` | `node.started`, `node.completed`, `node.failed`, `attachment` |
| `run.output` | `WorkflowOutputEvent` | `run.completed` |
| `run.cancelled`, `run.suspended`, `run.resumed`, `run.expired` | Made by the host | The public events of the same names |

**The built-in host** is sections 6.2 to 6.5 as they stand, with the tables of document 02: the lease columns of `runs`, `run_events`, `pending_requests` and `workflow_checkpoints`. It is the plugin `workflowhost.inprocess` (provider key `inprocess`), in `PrismRag.AI/Runs/InProcess`; its settings are the plugin's, under `PrismRag:Plugins:WorkflowHost:Options` (replica name, lease duration, poll interval, look batch, segment time limit). A replica holds a run under the lease columns and renews them at a third of the lease duration; a replica with the `runs` role looks for detached runs and runs whose lease ran out at half of it. An event is stored only while the replica holds the run, so a replica that lost it writes nothing more. A cancel of a run nobody holds ends it at once; one of a held run is flagged and the holder is told by notification.

**Prism Workflow as a host** (`workflowhost.prismworkflow`, release R4, moved from R3 on 2026-12-11; WP-6.18, built on Flowline 1.1.1). The plugin builds Prism Workflow's runtime in a container of its own, so that none of its services meets the platform's, without its HTTP interface, and maps the port onto it. A run is a Prism Workflow instance whose idempotency key is the run id and whose tenant is the workspace id in its text form:

| Port | Prism Workflow |
|---|---|
| `StartAsync` | The instance launcher, with the run id as idempotency key, the workspace id as tenant and the input as context. An interactive start sets `ClaimImmediately`, so the replica that took it claims the instance at once (median 1 ms to the first stored event in the probe); a detached one waits for a dispatcher. A second start is Prism Workflow's duplicate and changes nothing |
| `ReplyAsync` | `IInstanceControl.RespondAsync`, which stores the answer (one answer wins), writes `request.answered` and wakes the instance; the replica that took the reply then claims it, so the run resumes there at once, from the checkpoint that holds the request |
| `CancelAsync` | `IInstanceControl.CancelAsync`; a cancel of a held run reaches its holder through the control channel, and the holder's engine is cancelled with it |
| `ExpireAsync` | A compare-and-set of the instance from `AwaitingInput` to `Cancelled` with the reason `run.expired`, its requests dropped and `instance.cancelled` written with `expired: true`; a run that is not suspended is left as it is |
| `ObserveAsync` | Prism Workflow's event store read after a sequence, woken at once by this replica's in-process notification bus and read at an interval (`ObserveInterval`, 250 ms) for events another replica stores; it ends once the instance rests and its resting event (`workflow.waiting`, `workflow.terminated`, `instance.cancelled`) is read. Each Prism Workflow event is one host event with the same sequence (`PrismWorkflowEventMapper`); one it has no kind for is `custom` with its type kept |
| `GetStateAsync` | The instance store and the request store |
| `IWorkflowSource` | `SourceBackedWorkflowRegistry`, a Prism Workflow workflow source: the workflow `<kind>/<definition>` at the version of the definition's hash is resolved when it is first asked for, and its graph built by the platform for every execution. It fails rather than retries, and it stores its agents' updates (`LogAgentUpdates`) |
| `IHostRunObserver` | `RestingRunNotifier`, a notification sink on the replica that made the transition: it tells the observer after the status is written and before the resting event is stored, so an observer of the run's events finds the platform's projection written. A rest the run has already left when the observer would be told (a reply on another replica resumed it first) is not reported, as a late report would set the projection back; the next rest is (D-R1-104) |
| Checkpoints | The platform's checkpoint store, under Prism Workflow's sessions: Prism Workflow names a session by its instance, the platform by its run (`RunCheckpointStore`). Every execution runs inside the platform's scope of the run's workspace (`RunScopeMiddleware`) |

| Prism Workflow needs | The plugin supplies |
|---|---|
| Instance, event, log, approval, gate-policy, audit and request stores | Seven stores on PostgreSQL in the schema `prism_workflow` of the platform's database, every table deriving `workspace_id` from the tenant under the row-level policy of ADR-022, created by the platform's migration step (ADR-015); a host refuses to start against an older schema. Each store connection acts for the tenant of the work in progress — the port's workspace, or the run's — and the dispatcher's claims and the sweepers act in the system scope. An event whose sequence two replicas took at once is stored after the last, so the log stays gap-free |
| A control channel between replicas | `EventBusControlChannel`, over the platform's event bus |
| Its dispatcher and approval sweeper | Started only on hosts with the `runs` role; Prism Workflow's domain-event services and its retention are not run |

It offers the capabilities `ApprovalPolicies` (gates set per workspace outside the canvas) and `Rerun`, and `ExternalOperations` when the option `InstanceInterface` maps Prism Workflow's own instance interface under `/internal/prism-workflow` (off by default). That interface is for platform administrators, is left out of the API description and only reads: a run is found by its run id, the instance's correlation id, with `X-Tenant-Id` naming its workspace, and is acted on through the platform's run API, which applies the platform's permissions; every other method is refused with 405 (WP-6.18, deviation).

**What is not known yet.** The probe WP-3.14 answers these before the provider is planned in detail; each is a condition of ADR-028 or a risk to the mapping above. It answered them on 2026-11-28 against the package `OssBrewers.Prism.Workflows` 1.0.0 on nuget.org (Prism Workflow at `d315645`): questions 1 to 3 and 7 to 9 hold or hold with a known limit, request ports cannot yet be answered (5), agent updates are streamed but not stored (4), a re-claimed instance replays from its input rather than its last checkpoint, and an interactive start needs a claim on the starting replica to meet its first-event target (6). The answers, the changes Prism Workflow would need and the recommendation are in `Prism-RAG/spikes/prism-workflow/REPORT.md`. Re-run on 2026-12-12 against Flowline 1.1.0, which carries those changes, every question holds and all four conditions of ADR-028 are met, the fourth only once 1.1.0 is published on nuget.org (report, section 6).

1. Does Prism Workflow, built for the pinned Agent Framework version, load beside the platform without a second copy of the framework's assemblies?
2. Can its registry resolve a workflow that was not registered at start-up, or must one generic definition stand for every canvas — and if so, what becomes of gate policies, which Prism Workflow keys by workflow version?
3. Executors made by `IWorkflowNodeFactory` are framework executors, not Prism Workflow's own. Bound as raw nodes, are their custom events stored and delivered? Can a gate be placed on them at all?
4. Are the updates of an agent that a canvas node runs itself surfaced as events, token by token, or only those of Prism Workflow's own model executor?
5. Does a framework request port suspend an instance with no process holding it, and does a reply resume it on another replica?
6. How long after an interactive start does the first event arrive, given that Prism Workflow's dispatcher claims pending instances?
7. Is an idempotent start by run id enough for child runs to be re-attached after a recovery?
8. Can the runtime run with its HTTP interface unmapped and its background services limited to one host role?
9. Can the package and everything it depends on be restored from a public feed, and does each licence pass the gate of ADR-024?
### 6.4 Webhooks and embeds

A run that no member starts is the agent owner's, of the published version only, in a session marked with whom it is for (`AgentSession.ExternalUser`): `webhook:{id}` for a webhook's calls, `embed:{token}` for the visitors of an embed token, `schedule:{id}` for a schedule's runs. The owner's own list of sessions leaves them out, and a member cannot continue them.

**Webhooks** (FR-AGT-051). `/api/v1/hooks/agents/{agentId}/{pathToken}` takes the methods the webhook allows. The receiver finds the webhook by its agent and path token across workspaces, then works in its workspace: the method (405 with `Allow`), the client's address against the allow-list (read from `X-Forwarded-For` only when the call comes through a proxy in `PrismRag:Agents:Webhooks:TrustedProxies`), multipart (501), the body's size (413), the scheme's check, the body as JSON against the webhook's schema (400 with the fields). Every failed security check answers the same 401 `webhook.unauthorized`, and says which check failed only to the log. The schemes: a static header token; basic; HMAC-SHA256 of `{timestamp}.{body}` with `X-Timestamp` within the tolerance, a signature seen once in the window; a JWT signed with HS256, with its expiry, issuer and audience, and its `jti` seen once. Secrets compare in constant time and live in the secret store; rotation makes a new one and deletes the old, revocation deletes it and closes the path. The body is the run's query, as JSON, and Begin takes the fields it declares from it. The *accepted* mode answers 202 with the run's id at once; the *final* mode waits up to its limit and answers the run, or 202 when the run takes longer; either way the run goes on in a scope of its own. Every call is logged in `webhook_calls`, partitioned by month and kept 30 days, with its outcome and latency. The route class `Webhook` limits calls per client address and webhook (`ratelimit.webhook_per_minute`, 120).

**Schedules** (FR-AGT-052). `/api/v1/agents/{agentId}/schedules` keeps an agent's schedules in `agent_schedules`: five cron fields read in an IANA time zone with Cronos, the run's query and Begin's fields, the missed-run policy (`skip` or `run_once`), whether it is enabled, and the next time in UTC. `ScheduleRunner`, a hosted service of the hosts with the `scheduler` role, takes the lease `agents.schedules` every 15 seconds, finds the enabled schedules due across workspaces, and in each one's workspace starts a run of the published version as a webhook does, under the agent's owner in a session marked `schedule:{id}`, read to its end in a scope of its own. A schedule due longer ago than the grace (2 minutes) was missed while no scheduler ran: `skip` moves it to its next time and records why, `run_once` runs it once however many were missed. The next time is the first after now in the zone, so a time the clocks skip runs when they go forward and one they repeat runs once (WP-8.10).

**Embeds** (FR-AGT-053, FR-ID-031). An agent opened to the public (`is_public`, a published version) has embed tokens, issued through the Identity module's `IEmbedTokens` for the kind `agent`, each with the origins that may use it. `/api/v1/public/agents/{agentId}` gives the agent and, when it exposes them, Begin's fields; `…/runs` streams a run; `…/runs/{runId}/responses` answers what a run of the token's asks; `…/attachments` takes a file. A token for another agent, an agent no longer public, or no valid token answers the same 404 `agent.not_public`, so that whether the agent exists is not said.

## 7. Run events

Framework events are internal. The public contract (document 05 of the product specification, section 4.2) is produced by `RunEventProjector`:

| Framework or Prism-RAG workflow event | Public event |
|---|---|
| `WorkflowStartedEvent` | `run.started` |
| `NodeStartedEvent` / `NodeCompletedEvent` / `NodeFailedEvent` (custom `WorkflowEvent`s from `NodeExecutor`) | `node.started` / `node.completed` / `node.failed` |
| `AgentResponseUpdateEvent`, one public event per content, each with the host event's sequence; with text content | `content.delta` |
| … with reasoning content | `reasoning.delta` |
| … with function-call / function-result content | `tool.started` / `tool.completed` |
| `RequestInfoEvent` for an input port | `input.requested` + `run.suspended` |
| `RequestInfoEvent` for a tool approval | `approval.requested` + `run.suspended` |
| `AttachmentEvent` (custom) | `attachment` |
| `WorkflowOutputEvent` at completion | `run.completed`, once, when the run rests completed: its data holds every output, and its sequence is one past the host's last event, which no event of a completed run takes |
| `WorkflowErrorEvent`, `ExecutorFailedEvent` not handled by a node policy | `run.failed` |
| `SuperStepStartedEvent`, `SuperStepCompletedEvent`, `ExecutorInvokedEvent`, `ExecutorCompletedEvent` | Not public; recorded in the trace for the run timeline and telemetry |

Events are persisted before they are delivered, which gives resumable streams (`Last-Event-ID`), the run timeline in the UI, and an audit trail independent of the telemetry backend (NFR-OBS-006).

## 8. Tools

| Aspect | Design |
|---|---|
| Catalogue | `IAgentToolProvider` plugins describe tools; the Agents module exposes them at `/catalog/tools` with JSON Schemas for UI forms |
| Activation | For each Agent node the factory calls `CreateToolsAsync` with a `ToolActivationContext` (workspace, run, node configuration, resolved credentials, guarded `HttpClient`, sandbox) and receives `AITool`s. The node asks for them through `IAgentToolSource` in `PrismRag.AI`, which the tool framework implements; each call is limited to the node's tool timeout |
| Credentials | Stored through `ISecretStore`; revealed only into the activation context for the duration of the run; never placed in prompts, state, events or logs |
| Outbound HTTP | All tools and the HTTP request node use an `HttpClient` from `IGuardedHttpClientFactory` whose primary handler resolves the destination at connection time and rejects private, loopback, link-local and metadata addresses unless allow-listed (`PrismRag:Http:Outbound`), re-checking every redirect's connection (NFR-SEC-010) |
| Results | Treated as untrusted data: delimited in the prompt, size-capped, reduced by `ToolResultCompactionStrategy` when large |
| Approval | A tool is wrapped as approval-required (`ApprovalRequiredAIFunction`) when its descriptor or the node says so. The pending call becomes an `approval.requested` event; the Agent node keeps its conversation in the run's state, and the reply resumes it with approve or reject (`ToolApprovalResponseContent`) |
| Retrieval as a tool | `tools.retrieval` exposes dataset search as an `AIFunction` whose results are registered with the node's `RunSourceCollector` and then the run's citation registry, so the model cites them as `[n]` |
| Sub-agents | Another agent's published version as an `AIFunction` (`SubAgentBinder`) whose call runs it as a child run (`ChildRunSubAgentInvoker`) and returns its content. A run at the depth limit is given no sub-agent; an activation makes at most 10 calls; the child's tokens count as the node's. An agent is a canvas, not a framework agent, so `AsAIFunction()` does not apply |
| Loop protection | A guard stops repeated identical tool calls (same name and arguments) after a configurable count and returns an explanatory tool result to the model |

## 9. Model Context Protocol

**Client.** Workspaces register MCP servers (`mcp_servers`; header values in the secret store). An Agent node names a server, and optionally its tools, in its tool list; the tool activator resolves the server through `IMcpServerDirectory` (the Agents module) and makes its tools through `IMcpToolSource` (the `tools.mcp` plugin), which the plugin host counts as the `AgentTool` port. The plugin connects with the official `ModelContextProtocol` client over Streamable HTTP or SSE — stdio only when the operator enables it and lists the command — through the guarded outbound client, lists tools, and returns them; MCP client tools are `AIFunction`s, so they join `ChatOptions.Tools` directly, with the result policy, loop guard and approval wrapper of section 8. `McpToolProvider` is one server's tools as an `IAgentToolProvider`, which `TCK-TOOL` runs against. Connections are pooled per (workspace, server, version) with idle expiry; tool lists are cached, cleared on the server's change notification and listed again after `PrismRag:Agents:Mcp:ToolListRefresh` (a stateless server of the 2026-07-28 revision cannot announce a change); a call on a dropped connection is made once more on a new one; each call has the tool's timeout; server URLs pass the SSRF guard.

**Server.** `PrismRag.Api` hosts an MCP endpoint at `/mcp` with `ModelContextProtocol.AspNetCore`, exposing the tools in the product specification (document 05, section 6). Each tool is a thin wrapper over a module contract and runs under the caller's API-key identity and workspace scope; it is subject to the same authorization policies as the REST API. The transport is stateless: each request is handled within the HTTP request that carries it, so the tool runs under that request's authentication, workspace resolution and permission filter (the route needs the key scope `datasets:read`), with no session that could outlive or mix callers. `list_datasets` and `list_documents` read through `IKnowledgeBrowser` (Knowledge contracts), `retrieve` through `IRetrievalService`, `read_chunks` through `IChunkReader` and `IChunkStore`, `search_metadata` through `IChunkReader`; every dataset named is checked with `IDatasetCatalog.ReadableAsync` first, and one the caller may not read is answered as one that does not exist. The tools' input schemas are held by a snapshot test (WP-8.8).

**Outbound webhooks.** The Platform module keeps a workspace's subscriptions and their deliveries (document 02). It consumes the integration events `DocumentIngested`, `DocumentIngestionFailed`, `DatasetDeleted`, `SyncCompleted` (Connectors), `RunCompleted` and `RunSuspended` (the AI runtime) and `MessageFeedbackGiven` (Conversations) through the inbox (Platform is shared by every module and references none, so it reads each event by its type name into a record of its own, which a test holds to the publisher's contract), and turns each into a delivery to every enabled subscription that chose its type, with the first attempt scheduled in the same transaction. The `webhooks` queue's job posts the body through the guarded HTTP client, signed `X-PrismRag-Signature: t=<seconds>,v1=<hex HMAC-SHA256 of "t.body">` under the subscription's secret (kept in the secret store, shown once), and schedules the next attempt itself on 5xx, 408, 429 or no answer, after 1, 2, 4… minutes up to an hour, until 24 hours have passed (WP-8.9).

## 10. Code sandbox

Code nodes, the code tool and the calculation tool of agentic retrieval execute through the `ICodeSandbox` port; nothing user- or model-written runs in a host process.

**Selection.** A platform administrator selects the provider and edits its settings in the admin console (`/api/v1/admin/sandbox`, its `providers` with their settings schemas, and `:test`, which runs a trivial script). The selection is two platform settings, `sandbox.provider` and `sandbox.settings`; an empty provider falls back to the deployment's `PrismRag:Plugins:Sandbox:Provider`. A setting the provider's schema marks `writeOnly` is kept in the secret store and shown as a mask. Code nodes and code tools ask `ISandboxAccess` for the sandbox at each run, which applies the saved settings, secrets revealed, to every request (`SandboxRequest.Settings`), so a change of provider needs no change to an agent. A node type or a tool that runs code says so (`RequiresSandbox`): without a sandbox the agent's checklist reports `canvas.sandbox_missing` on it, a Code node fails with `code.sandbox_unavailable`, and the code tool answers that no sandbox is configured.

**Container provider.** Each run gets a short-lived container from a digest-pinned image (Python 3.13 and Node.js 22, both slim) through the Docker Engine API: the code, its inputs and its files go into a fresh volume at `/work` (files under `/work/in`); the code runs as `nobody` in `/work/out`, with no network (`none`; an operator may name a network that a run asking for one joins), a read-only root, no capabilities and `no-new-privileges`, a private `/tmp`, and limits on CPU, memory (swap included), processes and time; standard output and standard error are each cut at a limit while the rest is drained; what the code leaves in `/work/out` comes back as files; the container and its volume are removed after the run, and those an earlier process left behind are pruned. A Python program may define `main(**inputs)`, a JavaScript one `main(inputs)`; the value it returns is the result. A small pool of containers made ahead, per image and limits, saves the start of a run.

**Remote sandbox protocol.** `POST {url}/execute` with `{ language, code, inputs, files: [{ name, content (base64) }], timeoutMs, memoryBytes, allowNetwork }` answers `{ exitCode, stdout, stderr, result, files, durationMs, timedOut }`; `GET {url}/health` answers 200 when the executor can run code; an answer of 400 is a request the executor refuses, such as a language it does not run. A bearer token is sent when one is set. The client posts each run once: the hosts' standard retries are removed from it.

| Provider | Design |
|---|---|
| `sandbox.container` (default when enabled) | A pool of short-lived containers per language image; no network by default; read-only root filesystem; non-root user; CPU, memory, process and time limits; inputs and outputs exchanged as files in a temporary volume; images pinned by digest |
| `sandbox.remote` | The remote sandbox protocol: `POST /execute` with code, language, limits and file references → result, output streams, files. Lets an operator run executors on separate infrastructure |
| Hosted sandbox services, SSH host | Optional plugins |
| Agent Framework shell and Hyperlight helpers | Preview packages; may back optional sandbox plugins, never referenced by modules |
| Calculation tool for agentic retrieval | An in-process interpreter (`Jint`) restricted to a script-only profile: no host objects, no I/O, statement and time limits, memory cap. Chosen because it needs no infrastructure and exposes no host surface |

## 11. Agentic retrieval agent

Agentic mode is a `ChatClientAgent` composed explicitly — not a general-purpose preset — so its behaviour is minimal and testable.

| Element | Composition |
|---|---|
| Instructions | The assistant's agentic template (default shipped; editable per assistant) |
| Tools | `grep_chunks`, `search_keyword_chunks`, `search_semantic_chunks`, `search_metadata`, `list_chunks`, `navigate_tree`, `navigate_structure` (the last two only when compiled artifacts exist), `web_search` (only when enabled for the turn), `think`, `run_script` |
| Planning | `TodoProvider` |
| Context control | `CompactionProvider` with the automatic pipeline strategy |
| Budget | Effort level sets iteration cap, tool-call cap, token cap and time cap (document 06, section 9) |
| Citations | Every tool result line carries a reference handle registered in the run's citation registry; the final answer's markers are validated against it |
| Progress | Tool calls are projected to user-safe `progress` events (FR-RET-053) |

`Microsoft.Agents.AI.Harness` (`HarnessAgent`, created with `chatClient.AsHarnessAgent(options)`) is used for the optional **deep agent** node preset, where its bundled to-do, modes, file memory and approval behaviour is wanted.

## 12. Protocol adapters

| Surface | Design |
|---|---|
| OpenAI-compatible chat completions | Implemented in `PrismRag.Api` over module contracts and stable framework primitives. The framework's hosting packages offer equivalent endpoints (`MapOpenAIChatCompletions`, `MapOpenAIResponses`) but are pre-release; the adapter can switch to them when they stabilise without changing the public contract (ADR-017). `ModelTargetResolver` reads `model`: an assistant goes to `IAssistantCompletionService`; a published agent to `IAgentCompletions` (Agents contracts), which starts a run as the run routes do, the caller's own, in their session; a model to the gateway's `IModelResolver` under the features `openai.chat` and `openai.embeddings`, so that the call is metered under the caller. `IModelDirectory` (Models contracts) lists the workspace's usable models for `/models`. |
| Responses-style endpoint | `POST /openai/v1/responses` beside the chat completions (FR-API-011), on when `PrismRag:Adapters:Responses:Enabled` is true: a published agent's run through `IAgentCompletions`, its events as the response's `output` items (`reasoning`, `function_call`, `function_call_output`, `message`) or as the Responses event stream. Implemented over stable primitives for the reason the chat completions are (ADR-017). |
| Agent-to-Agent, AG-UI | Optional adapter projects (`PrismRag.Adapters.A2A`, `PrismRag.Adapters.AgUi`) on the framework's preview hosting, loaded as dynamic plugins of the port `ProtocolAdapter`, since no host may resolve a preview package; off until a deployment enables them. Both run a published agent through `PublishedAgent` (`PrismRag.Adapters.Common`), an `AIAgent` over `IAgentCompletions`, so that a run is the caller's run of the published version, metered and recorded like any other, rather than through the agent's workflow directly. AG-UI maps `MapAGUIServer` per request. A2A maps its own routes per agent — the card and the JSON-RPC binding — over the hosting's `AIHostAgent`, session store and isolation-scoped task store, with a task handler of its own on the A2A library's public types, because the hosting registers its task-returning handler internally at 1.28.0-preview (WP-10.6). |
| Developer UI | The framework's DevUI may be mapped in development builds only. |
| Declarative workflows | An optional import/export adapter (`PrismRag.Adapters.Declarative`, compiled in, enabled as a plugin) converts between the canvas document and the framework's declarative workflow format for interoperability; it is not the storage format (ADR-010). It converts a chain of Begin, Message, Variable assigner (`set`) and Await response nodes with simple references, both ways, and reports everything else; an exported workflow is one `DeclarativeWorkflowBuilder` builds (WP-10.6). |

## 13. Testing seams

| Seam | Purpose |
|---|---|
| `ScriptedChatClient` | A deterministic `IChatClient` that returns scripted responses, tool calls and streaming chunks; used by unit and workflow tests |
| `RecordingChatClient` / `ReplayChatClient` | Delegating clients that record real provider exchanges to cassette files and replay them; integration tests run offline and deterministically |
| `HashEmbeddingGenerator` | Deterministic embeddings derived from token hashes, with controllable similarity; used wherever real embeddings are not under test |
| `InProcessExecution.Lockstep` | Deterministic event order for workflow tests |
| In-memory plugins for every port | Fast module tests without containers |
| `FakeTimeProvider` | Time-dependent behaviour (leases, schedules, limits) |

These live in `PrismRag.Testing` and are part of the plugin SDK so that plugin authors use the same tools.

## 14. Framework surface to re-verify at the pinned version

WP-0.6 compiles a small probe project against 1.28.0 that references each member below and fails the build if any is missing or changed. The probe stays in the solution as an early warning for future upgrades.

| Package | Members |
|---|---|
| `Microsoft.Agents.AI.Abstractions` | `AIAgent` (`RunAsync`, `RunStreamingAsync`, `CreateSessionAsync`, `SerializeSessionAsync`, `DeserializeSessionAsync`), `AgentSession.StateBag`, `AgentResponse`, `AgentResponseUpdate`, `AgentRunOptions`, `AIContextProvider` (`ProvideAIContextAsync`, `StoreAIContextAsync`, `InvokingContext`, `InvokedContext`), `AIContext`, `ChatHistoryProvider` (`ProvideChatHistoryAsync`, `StoreChatHistoryAsync`), `DelegatingAIAgent` |
| `Microsoft.Agents.AI` | `ChatClientAgent`, `ChatClientAgentOptions` (`ChatOptions`, `ChatHistoryProvider`, `AIContextProviders`), `AsAIAgent`, `AsBuilder`, `AIAgentBuilder.Use` / `UseOpenTelemetry` / `UseLogging`, `AsAIFunction`, `CompactionProvider` and the listed strategies, `TodoProvider`, `AgentSkillsProvider` / `AgentSkillsSource`, `ToolApprovalAgent` |
| `Microsoft.Agents.AI.Workflows` | `WorkflowBuilder` (`AddEdge`, `AddEdge<T>` with condition, `AddFanOutEdge`, `AddFanInBarrierEdge`, `WithOutputFrom`, `Build`), `Executor`, `Executor<TInput>`, `MessageHandlerAttribute`, `IWorkflowContext` (`SendMessageAsync`, `YieldOutputAsync`, `AddEventAsync`, `ReadStateAsync`, `QueueStateUpdateAsync`, `RequestHaltAsync`), `RequestPort.Create`, `BindExecutor` (executor) and `BindAsExecutor` (workflow, agent, request port), `InProcessExecution` (`RunStreamingAsync`, `ResumeStreamingAsync`, `Lockstep`), `StreamingRun` (`WatchStreamAsync`, `SendResponseAsync`, `CancelRunAsync`), `CheckpointManager` (`CreateJson`, `GetLatestCheckpointAsync`), `ICheckpointStore<T>`, `CheckpointInfo`, `ExternalRequest`, `ExternalResponse`, the event types in section 7, `AgentWorkflowBuilder` factories |
| `Microsoft.Agents.AI.Harness` | `HarnessAgent`, `HarnessAgentOptions`, `AsHarnessAgent` |
| `Microsoft.Extensions.AI` | `IChatClient`, `ChatClientBuilder` (`UseOpenTelemetry`, `UseFunctionInvocation`, `Use`), `IEmbeddingGenerator<,>`, `AIFunction`, `AIFunctionFactory`, `ChatOptions`, `ChatResponseFormat.ForJsonSchema`, `TextReasoningContent`, `FunctionCallContent`, `FunctionResultContent`, `UsageDetails` |
| `ModelContextProtocol` | Client creation over HTTP transports, tool listing as `AIFunction`s; server registration and endpoint mapping in `ModelContextProtocol.AspNetCore` |

If a member differs at a later version, the adapter in `PrismRag.AI` absorbs the difference; module code depends only on `PrismRag.AI` and `PrismRag.Abstractions.Agents`.

**What the probe found at 1.28.0.** All of the above is present. Three behaviours shape the adapter layer, and each is pinned down by a test in `tests/PrismRag.FrameworkProbe` (the full record is `ProbeFindings.md` in that project):

| Finding | Consequence for the design |
|---|---|
| The compaction provider and its strategies are marked experimental (diagnostic `MAAI001`) although they ship in a stable package | `PrismRag.AI` reaches compaction only through an interface of its own (`CompactionSelector.ProviderFor`, WP-6.6); the suppression lives in that one adapter file. Sections 1 and 3.4 name the framework types, but no module or node may reference them directly |
| An executor may yield only the output types it has declared | `NodeExecutor` declares its yielded types when it configures its protocol, and the canvas compiler derives them from the node's output ports (section 5) |
| Workflow state is private to the executor that wrote it unless a scope name is given; a read without one returns the default value silently | `VariableStore` always reads and writes under a named scope for the run, and takes the scope as a required argument (section 5) |
