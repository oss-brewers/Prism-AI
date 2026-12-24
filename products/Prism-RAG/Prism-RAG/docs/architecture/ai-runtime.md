# AI runtime

**Level:** Intermediate → Advanced · **Status:** Designed — the model gateway arrives with Phase 2 (R1), the canvas compiler and run service with WP-3.5 and WP-3.6 (R1), agents and chat with WP-4.8 (R1), the full agent and workflow runtime, tools, MCP and the sandbox with Phase 6 (R3). What exists today: the probe that compiled and ran every framework type and member the design relies on against Agent Framework 1.28.0 (WP-0.6), the agent-facing contracts in `PrismRag.Abstractions.Agents`, and the empty `PrismRag.AI` project that will hold the integration

## In short

Prism-RAG builds no agent loop, graph engine, checkpoint mechanism or tool-calling protocol of its own: those come from **Microsoft Agent Framework for .NET** and **`Microsoft.Extensions.AI`** (ADR-002, ADR-003). Prism-RAG adds a thin layer: a **model gateway** that turns a stored model reference into a ready client with metering, limits and resilience; a **factory** that builds framework agents from stored configuration; a **compiler** that turns a canvas drawing into a framework workflow; and a **run service** that starts, suspends, resumes and recovers runs with durable checkpoints. Agents, ingestion pipelines and compilation runs all execute the same way.

## Concept map

| Product concept | Framework construct | Prism-RAG adds |
|---|---|---|
| Chat or embedding model | `IChatClient`, `IEmbeddingGenerator<string, Embedding<float>>` | Model resolver and gateway pipeline |
| Agent (model + instructions + tools) | `ChatClientAgent` via `chatClient.AsAIAgent(ChatClientAgentOptions)` | `AgentFactory` from stored configuration |
| Injected context (knowledge, memory) | `AIContextProvider` | `KnowledgeContextProvider`, `MemoryContextProvider` |
| Conversation history | `ChatHistoryProvider` | `ConversationHistoryProvider` over the Conversations store |
| Conversation state | `AgentSession` | Persistence of the serialised session |
| History summarisation | `CompactionProvider` and its strategies | Strategy chosen from node settings and context size |
| Tool | `AITool` / `AIFunction` | Tool catalogue, credentials, SSRF-guarded HTTP |
| Graph of steps | `WorkflowBuilder` → `Workflow`, `Executor`s | Canvas compiler |
| Pause for a human | `RequestPort` → `RequestInfoEvent` → `SendResponseAsync` | Suspended-run lifecycle and resume API |
| Checkpoint and resume | `CheckpointManager.CreateJson(ICheckpointStore<JsonElement>)` | `PostgresCheckpointStore`, recovery |
| Multi-agent patterns | `AgentWorkflowBuilder` (sequential, concurrent, hand-off, group chat, Magentic) | Multi-agent node presets |
| Tracing | `UseOpenTelemetry()` | Source names, content-capture policy |
| Deterministic tests | `InProcessExecution.Lockstep` | Used by every workflow test |

Nothing in this table needs a preview package. Preview framework packages (hosting, A2A, AG-UI, DevUI, shell tools) are confined to optional adapters and never referenced by modules (architecture principle 10).

## Model gateway

*Phase 2 — WP-2.1 to WP-2.8; the resolver and its client cache arrived with WP-2.2.* The Models module turns a model reference into a client. Every model call in the product goes through it.

```csharp
// PrismRag.Models.Contracts (WP-2.2); a null model takes the default for the capability
public interface IModelResolver
{
    ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default);
    ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default);
    ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default);
    // speech to text, text to speech, document recognition, describe, resolve default …
    IModelResolver InWorkspace(WorkspaceId owningWorkspace);
}
public readonly record struct ModelRef(string Model, string Instance, string Provider);   // "model@instance@provider"
public sealed record ModelUse(string Feature, string? ResourceId);                        // for metering: "chat", "ingestion.embed", …
```

The resolver works in the workspace the request or job acts in. A feature that names no model gets the workspace's default for the capability, then the operator's platform default, and otherwise fails with `model.not_configured`. A model that is unknown, disabled or unable to do what is asked is refused with a `model.` code, thrown as `ModelResolutionException`. Provider clients are kept for 30 minutes after their last use and are made again whenever the instance's endpoint, region, settings or credential change. No code but the resolver asks a provider plugin for a client; an architecture test checks this.

The resolver asks the provider plugin (`IModelProviderPlugin` with its `IChatModelFactory`, `IEmbeddingModelFactory`, … — see [Port reference](../extending/port-reference.md#modelprovider--imodelproviderplugin)) for a raw client and wraps it, outermost first:

```text
caller
  → UsageMeteringChatClient        tokens, latency, outcome per workspace, user, feature, resource, model
  → RedactionChatClient            optional IRedactor on outbound content
  → OpenTelemetry (framework)      generative-AI spans and metrics; content capture off by default
  → RateLimitingChatClient         per-instance token and request budgets; interactive calls fail fast, background calls wait
  → FunctionInvokingChatClient     the framework's tool loop, where tools are supplied
  → ModelGroupFailoverChatClient   optional ordered failover across a model group
  → provider client                from the plugin; HTTP resilience on its HttpClient
```

| Concern | Design |
|---|---|
| Resilience | `Microsoft.Extensions.Http.Resilience` per instance: total timeout, retry with jitter honouring `Retry-After` (idempotent failures, before the first streamed token), circuit breaker, concurrency limiter |
| Rate limits | Token-bucket and concurrency per instance; background features take a lower-priority lane than interactive chat |
| Usage | One `UsageRecord` per call through a buffered channel to `IUsageSink`; never blocks the call |
| Tokens | `Microsoft.ML.Tokenizers` by `ModelDescriptor.TokenizerId`; a fallback tokenizer with a 10 % safety margin |
| Structured output | `ChatResponseFormat.ForJsonSchema` and typed `GetResponseAsync<T>`; one repair re-prompt on invalid JSON |
| Reasoning | Reasoning content kept separate from answer text in streaming and storage |
| Client lifetime | Cached per (workspace, model reference, credential version) |

Model selection: the model named on the resource; else the workspace default for the capability; else the platform default; else a specific problem code. A shared resource resolves models in its owning workspace. Capability mismatches are rejected at configuration time and again at run time.

## Agents

`AgentFactory` in `PrismRag.AI` is the only place that calls `AsAIAgent`. It maps stored configuration onto the framework: the gateway's `IChatClient` and generation parameters into `ChatClientAgentOptions.ChatOptions`; the system prompt (after variable substitution) into `ChatOptions.Instructions`; catalogue tools, MCP tools and sub-agents into `ChatOptions.Tools`; knowledge and memory into `AIContextProviders`; history into `ChatHistoryProvider`; telemetry, usage, citations and guard rails into `agent.AsBuilder().UseOpenTelemetry(sourceName).Use(…).Build()`.

| Context provider | Supplies | Used by |
|---|---|---|
| `KnowledgeContextProvider` | Runs the retrieval pipeline for the message, fits passages into the budget, returns numbered sources and citation instructions; records which passages were supplied | Chat assistants, Agent nodes with datasets (WP-4.8) |
| `MemoryContextProvider` | Matching memory items, as `<memory>` blocks in the instructions; writes the exchange to the memories, which extract it in the background; a failed search or write leaves the run as it is | Agent nodes with memory (WP-7.8, built) |
| `AttachmentContextProvider` | Parsed text of attached files within a budget | Runs with uploads |
| `VariableContextProvider` | Resolved prompt variables | Assistants with variables |

The framework's `CompactionProvider`, `TodoProvider` and `AgentSkillsProvider` are used unchanged. History always comes from Prism-RAG storage, never from provider-side conversation storage, so behaviour is identical across providers. Compaction is a sliding window of *N* turns, or (the default for Agent nodes with tools) a pipeline that reduces tool results, summarises the oldest turns, slides and truncates, triggered at 80 % of the context window.

## Canvas compilation

Agents and custom pipelines are drawn on a canvas and stored as a versioned JSON document (ADR-010): `schemaVersion`, `kind` (`agent` or `pipeline`), `variables`, `nodes` (`id`, `type`, `config`), `edges` (`from`, `port`, `to`) and a presentation-only `layout`. References use `{{scope.path}}` with scopes `sys`, `conv`, `env`, `loop`, `item` or a node id; prompt fields accept a sandboxed Liquid-compatible template; secrets are never stored in the document.

`CanvasCompiler` turns a validated document into a framework `Workflow`. Compilation is pure and deterministic, so a checkpoint taken in one process can be resumed in another; compiled workflows are cached by definition hash.

```mermaid
flowchart LR
    DOC[Canvas document] --> VAL[Validate<br/>schema, references, reachability]
    VAL --> PLAN[Plan<br/>nodes to factories,<br/>edges to routes]
    PLAN --> EXE[IWorkflowNodeFactory.CreateExecutor<br/>per node]
    EXE --> WB[WorkflowBuilder<br/>AddEdge, AddFanOutEdge,<br/>AddFanInBarrierEdge, BindAsExecutor]
    WB --> WF[Workflow]
    WF --> CACHE[(Compiled-workflow cache<br/>key: definition hash)]
```

**Messages and state.** An edge carries a small activation, `NodeActivation(FromNodeId, Port, Step)`; data lives in workflow state: node outputs in scope `nodes`, variables in `conv` and `loop:<nodeId>`, system values in `sys`, and anything over 64 KiB as a `BlobRef` handle. `VariableStore` reads and writes through named state scopes (the framework's state is private to an executor without a scope name, a finding of WP-0.6).

**Node base class.** Every node executor derives from `NodeExecutor`, which checks the run's step, time and token limits, resolves inputs, emits `NodeStartedEvent`, runs the node under its error policy (retries, then fail, default output or error port), writes outputs, emits `NodeCompletedEvent` or `NodeFailedEvent`, and sends the activation on the chosen port. Handlers use the framework's `[MessageHandler]` attribute with its source generator; an executor yields only the output types it declares (another WP-0.6 finding).

| Node | Compiles to |
|---|---|
| Begin | The workflow's start executor; validates input and seeds `sys` and `conv` |
| Agent | `AgentNodeExecutor`: a `ChatClientAgent` from `AgentFactory`, `RunStreamingAsync`, updates forwarded as events |
| Retrieval | `RetrievalNodeExecutor` calling `IRetrievalService` |
| Await response | A `RequestPort` bound as an executor between a pre- and a post-executor |
| Switch, Categorize | One conditional edge per case or category plus the default |
| Parallel | `AddFanOutEdge` to each branch, `AddFanInBarrierEdge` to a join |
| Loop | Body in the same graph; head and tail executors with a counter |
| Iteration | Body as a separate workflow; one **child run** per item with bounded concurrency and deterministic child run ids, so a resumed parent re-attaches to finished children |
| Code | `ICodeSandbox.ExecuteAsync` |
| HTTP request | The SSRF-guarded client |
| Multi-agent presets | `AgentWorkflowBuilder`, bound with `BindAsExecutor` |

Ingestion pipelines use the same compiler with the pipeline node catalogue (Begin, Parser, chunkers, Transformer, Compiler, Indexer), exchanging handles to blob-stored stage results ([Ingestion pipeline](ingestion-pipeline.md#pipelines-are-workflows)). Plugin nodes come from `IWorkflowNodeFactory` ([Extending: canvas nodes](../extending/agent-tools-nodes-and-context-providers.md#canvas-nodes--iworkflownodefactory)).

## Runs, checkpoints and human-in-the-loop

`IWorkflowRunService` in `PrismRag.AI` is the single entry point for executing compiled workflows: `StartAsync` (interactive, streams to the caller), `StartDetachedAsync` (enqueued for a worker), `ResumeAsync(run, reply)`, `ObserveAsync(run, afterSequence)` (replay persisted events, then follow live) and `CancelAsync`.

```mermaid
stateDiagram-v2
    [*] --> Queued: start detached
    [*] --> Running: start interactive
    Queued --> Running: worker leases run
    Running --> Suspended: RequestInfoEvent (input or approval)
    Suspended --> Running: reply received
    Running --> Succeeded: output, no pending requests
    Running --> Failed: unhandled failure or limit
    Running --> Cancelled: cancel
    Running --> Running: host lost, recovered from last checkpoint
    Suspended --> Cancelled: cancel
    Suspended --> Expired: optional time limit
```

**Execution** (built-in host): compile or fetch the workflow; create the `runs` row and `CheckpointManager.CreateJson(postgresCheckpointStore)`; `InProcessExecution.RunStreamingAsync(workflow, input, checkpointManager, sessionId: runId)`; project each framework event to a public run event, append it to `run_events` with a sequence number **before** delivering it; heartbeat the run lease. On a `RequestInfoEvent`, persist a pending request, mark the run `Suspended`, emit `input.requested` or `approval.requested` and `run.suspended`, and end the execution: **no process holds a suspended run**. On completion, persist outputs and usage and publish `RunCompleted` through the outbox.

**Resume:** validate the reply (idempotent on request id), recompile the same definition version, `GetLatestCheckpointAsync(runId)`, `ResumeStreamingAsync`, `SendResponseAsync`, continue.

**Recovery:** the `runs` worker role resumes runs whose lease expired from their latest checkpoint. Work since then repeats, so effects are guarded: model calls simply repeat; tools with side effects get an idempotency key (run, node, step, call index) or the run suspends for confirmation; user messages are de-duplicated by event sequence; memory writes and documents upsert by deterministic key.

**Checkpoints:** `PostgresCheckpointStore : ICheckpointStore<JsonElement>` over `workflow_checkpoints`, each value wrapped in an envelope `{ format, frameworkVersion, definitionHash, compressed, payload }` so upgrades can detect older checkpoints; compressed, capped at 4 MiB by default; all kept while a run is active, only the last after completion.

**Limits:** 500 steps per run (every node the run starts, counted in its checkpointed state, so across resumes), 30 minutes per execution segment, sub-agent depth 3, iteration concurrency per node capped by the host, tokens and concurrent runs per workspace by quota. Cancellation calls `StreamingRun.CancelRunAsync()` and cancels the linked token.

**Public run events** are projected from framework events: `run.started`, `node.started`/`node.completed`/`node.failed`, `content.delta`, `reasoning.delta`, `tool.started`/`tool.completed`, `input.requested`, `approval.requested`, `run.suspended`, `attachment`, `run.completed`, `run.failed`. Superstep and executor events are not public; they feed the run timeline and telemetry. Because events are persisted before delivery, streams resume with `Last-Event-ID`.

## The workflow host port

*Designed — WP-3.15 (port), WP-3.6 (built-in host), WP-6.18 (Prism Workflow host); ADR-028.* The run service owns what a run *means* (definition, admission, the `runs` row, public events, limits); an `IWorkflowHost` owns what keeps it *alive* (executing supersteps, which replica holds it, pending requests, the stored event history, take-over). The host never sees a canvas: it stores a `WorkflowRef` and asks `IWorkflowSource` for the graph at every start, resume and recovery, and calls `IHostRunObserver` whenever a run comes to rest. It uses the platform's `ICheckpointStore<JsonElement>`, so checkpoints have one home under every host. Providers: `workflowhost.inprocess` (the design above, PostgreSQL alone), `workflowhost.memory` for tests, and `workflowhost.prismworkflow`, Prism Workflow with its stores on PostgreSQL under the platform's row-level security, built only if the probe WP-3.14 confirms four conditions (.NET 10 and the pinned framework version; workflows not registered at start-up; compiler-made executors, events and request ports behave as the kit demands; a public package feed). Details on [Extending: the workflow host port](../extending/agent-tools-nodes-and-context-providers.md#the-workflow-host-port).

## Tools, MCP and the sandbox

| Area | Design | Arrives with |
|---|---|---|
| Tools | `IAgentToolProvider` plugins describe and create `AITool`s with a `ToolActivationContext` (workspace, run, settings, resolved credentials, guarded `HttpClient`, sandbox). Credentials through `ISecretStore`, never in prompts, state, events or logs. Results are untrusted data, size-capped. Approval-required tools surface as `approval.requested`. A loop guard stops repeated identical calls. Sub-agents via `AsAIFunction()` with depth and budget limits | WP-6.8 (R3) |
| MCP client | `McpToolProvider` connects with the official `ModelContextProtocol` client over Streamable HTTP or SSE (stdio only if the operator allows), pooled per workspace and server, SSRF-guarded | WP-6.9 (R3) |
| MCP server | `/mcp` on the API host with `ModelContextProtocol.AspNetCore`, each tool a thin wrapper over a module contract under the caller's API key and workspace | WP-8.8 (R4) |
| Sandbox | All user- and model-written code through `ICodeSandbox`. `sandbox.container`: short-lived containers per language image, no network by default, read-only root, non-root user, CPU, memory, process and time limits, images pinned by digest. `sandbox.remote`: `POST /execute` on separate infrastructure. Calculations in agentic retrieval use `Jint` restricted to a script-only profile | WP-6.10 (R3) |
| Protocol adapters | Own OpenAI-compatible chat completions over module contracts (ADR-017); optional A2A and AG-UI adapters on the framework's preview endpoints, off by default; DevUI in development builds only | WP-4.9, WP-6.12, WP-10.6 |

See [Extending: agent tools, nodes and context providers](../extending/agent-tools-nodes-and-context-providers.md) for the contracts a plugin implements.

## Testing seams and framework verification

`PrismRag.Testing` ships `ScriptedChatClient`, `RecordingChatClient`/`ReplayChatClient` with cassettes, `HashEmbeddingGenerator` and in-memory plugins for every infrastructure port (ADR-027, available now); workflow tests run with `InProcessExecution.Lockstep` and fake time.

The framework surface the design depends on was first read from the framework source at tag `dotnet-1.16.0`, then compiled and run against the pinned 1.28.0 by the probe in [`tests/PrismRag.FrameworkProbe`](../../tests/PrismRag.FrameworkProbe) (WP-0.6, `./build.ps1 arch`). Every type and member exists; three behaviours differ from what the design assumed and are now designed around: compaction strategies are marked experimental (reached only through an adapter), an executor may yield only declared output types, and workflow state needs a scope name. Upgrading the framework means re-running the probe first.

## Related

- [System overview](system-overview.md), [Retrieval pipeline](retrieval-pipeline.md), [Ingestion pipeline](ingestion-pipeline.md), [Security model](security-model.md)
- [Extending: agent tools, nodes and context providers](../extending/agent-tools-nodes-and-context-providers.md), [port reference](../extending/port-reference.md)
- [Guide: model providers](../guide/model-providers.md), [agents and workflows](../guide/agents-and-workflows.md), [tools, MCP and sandbox](../guide/tools-mcp-and-sandbox.md), [memory](../guide/memory.md)
- Specification: [design 04 — AI runtime on Microsoft Agent Framework](../../../design/04-ai-runtime-agent-framework.md); ADR-002, ADR-003, ADR-010, ADR-017, ADR-025, ADR-027, ADR-028; [implementation phase 2](../../../implementation/03-phase-2-model-gateway.md), [phase 6](../../../implementation/07-phase-6-agents-and-workflows.md)
