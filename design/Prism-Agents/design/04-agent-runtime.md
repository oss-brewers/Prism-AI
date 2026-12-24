# 04 — Agent Runtime

Prism-Agents builds no agent loop, no tool-calling protocol and no graph engine. The loop is Microsoft Agent Framework's `ChatClientAgent` over the `FunctionInvokingChatClient` of `Microsoft.Extensions.AI`. This document specifies what Prism-Agents adds around that loop: the agent definition, the run, the step, limits and budgets, events, hooks, structured output and multi-agent orchestration. It satisfies sections 6, 7.1 and 7.6 of the requirements.

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

Framework type and member names were verified by reflection over the packages of Agent Framework 1.28.0 and `Microsoft.Extensions.AI` 11.0.1, and by the probe that Prism-RAG keeps against the same versions. Version 1.0 targets Agent Framework 1.29 (decision D9), which was not available when this was written. Section 12 lists the surface that the probe project re-verifies on every upgrade.

## 1. Concept map

| Prism-Agents concept | Framework construct | Prism-Agents adds |
|---|---|---|
| Agent | `ChatClientAgent`, made with `chatClient.AsAIAgent(ChatClientAgentOptions)` | `AgentDefinition`, a version and a configuration hash, the catalogue (section 2) |
| The agent as others see it | `AIAgent` | `PrismAgent : AIAgent`, which starts a run (section 3) |
| Model | `IChatClient` | The gateway pipeline ([05](05-model-gateway.md)) |
| The loop | `FunctionInvokingChatClient` | One step per call, the step journal beneath it, limits (sections 5 and 6) |
| Tool | `AIFunction` | A descriptor with a risk class, and the tool pipeline, attached through `FunctionInvokingChatClient.FunctionInvoker` ([06](06-tools-and-guardrails.md)) |
| Context source | `AIContextProvider` | A wrapper that records what each provider supplied ([07](07-context-memory-and-knowledge.md)) |
| History store | `ChatHistoryProvider` | `StoredChatHistoryProvider` over the session store |
| Context strategy | `IChatReducer` | Built-in strategies, and a check that no strategy breaks a tool call from its result |
| Session | `AgentSession` and its `StateBag` | `PrismAgentSession`, which carries the session id and the tenant |
| Structured output | `ChatResponseFormat.ForJsonSchema` | Validation and repair (section 9) |
| Agent as a tool | `agent.AsAIFunction(…)` | A child run, under the limits and the budget of the whole tree (section 10) |
| Workflow of agents | `WorkflowBuilder`, `AgentWorkflowBuilder` | Limits across the tree, attribution of events |
| Approval protocol | `ToolApprovalRequestContent`, `ToolApprovalResponseContent` | Spoken at the `AIAgent` surface only (section 3) |
| Tracing | `UseOpenTelemetry(sourceName, configure)` on agents and chat clients | Source names, tenant attributes, the content policy ([11](11-observability-hosting-and-operations.md)) |

Nothing in this table needs a preview package, and one row needs an experimental type: the built-in context strategies use the framework's compaction strategies, which are marked experimental in a stable package. They are reached through one adapter file ([07](07-context-memory-and-knowledge.md), section 3).

## 2. Defining an agent

```csharp
namespace Prism.Agents;

public sealed record AgentDefinition
{
    public required string Name { get; init; }                          // lower-case letters, digits, hyphen, underscore; at most 64
    public string? Version { get; init; }                               // null: derived from the configuration hash
    public string? Description { get; init; }
    public required string Instructions { get; init; }
    public required ModelRef Model { get; init; }                       // "provider/model"
    public IReadOnlyList<ModelRef> FallbackModels { get; init; } = [];
    public ModelParameters Parameters { get; init; } = new();           // temperature, top-p, maximum output tokens, …
    public IReadOnlyList<ToolBinding> Tools { get; init; } = [];
    public IReadOnlyList<McpServerBinding> McpServers { get; init; } = [];
    public GuardrailSet Guardrails { get; init; } = GuardrailSet.None;
    public ApprovalPolicy Approvals { get; init; } = ApprovalPolicy.None;
    public OutputSchema? Output { get; init; }
    public RunLimits Limits { get; init; } = RunLimits.Default;
    public ContextOptions Context { get; init; } = new();               // history strategy, context providers
    public IReadOnlyList<string> Handoffs { get; init; } = [];          // agents this one may hand the conversation to
    public IReadOnlyList<DelegateBinding> Delegates { get; init; } = []; // agents this one may call as tools
    public HookSet Hooks { get; init; } = HookSet.None;
}
```

*Revised 2026-12-23 (WP-1.1):* as built, `Model` is a `ModelTarget` of Prism Gateway, as [05](05-model-gateway.md), section 3 has it, and `Context` holds the framework's context providers. `Tools` binds each `AIFunction` to its `ToolDescriptor` ([06](06-tools-and-guardrails.md), section 1); two definitions are equal when their descriptors are, since a function is code. `McpServers`, `Guardrails`, `Handoffs`, `Delegates` and `Hooks` join the record with the work packages that give them content (2.7, 2.8, 7.3, 7.2, 1.10). `AgentBuilder.Build()` makes the checks of section 2.4 that need nothing of the host; the checks against the deployment's ceiling and Prism Gateway's catalogue run when the host starts. A tool added with `AddTool(function)` and no risk class takes the class the function declares under `prism.tool.risk`, as a tool package or an adapter declares it, and is refused with `tool.risk_missing` when it declares none.

A developer writes a definition with the builder (AGT-1):

```csharp
builder.Services.AddPrismAgents(builder.Configuration)
    .AddAnthropic()
    .AddAgent("support", agent => agent
        .WithInstructions("You resolve order problems. Be brief, and never promise a refund you have not made.")
        .UseModel("anthropic/claude-sonnet-5-5")
        .AddTool(Orders.Find, ToolRisk.ReadOnly)
        .AddTool(Orders.Refund, ToolRisk.Destructive)
        .RequireApproval(rule => rule.ForRisk(ToolRisk.Destructive).AssignTo("group:support-leads"))
        .WithLimits(limits => limits with { MaxSteps = 12 })
        .WithOutput<Resolution>());
```

### 2.1 Version and configuration hash

| Rule (AGT-16) | Detail |
|---|---|
| The hash | SHA-256 over a canonical JSON form of the definition: name, instructions, models, parameters, each tool's name, description, schema and risk class, MCP bindings, guardrail identifiers and settings, the declarative part of every approval rule, the output schema, limits, context options, and the name and hash of every agent it may hand off to or delegate to |
| The version | When `Version` is null it is `h` followed by the first twelve hexadecimal digits of the hash. A definition that changes therefore gets a new version without anyone remembering to raise one |
| A named version | A developer may name a version. `agent_versions` records the hash it was first seen with. A process that registers the same name and version with another hash is refused at start-up, with `agent.version_conflict` |
| What the hash cannot see | Code: the body of a tool, a predicate of an approval rule, a hook. Changing such code under an unchanged version is the developer's decision, and the documentation says so |
| The run record | Stores the name, the version and the hash in effect (section 4) |
| Agents reached from this one | Their hashes are part of this agent's hash. The set of agents that a run can reach is therefore as fixed as the version it started under |

### 2.2 The catalogue

```csharp
public interface IAgentCatalog
{
    ValueTask<AgentDescriptor?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct);   // null version: the current one
    IReadOnlyList<AgentDescriptor> Registered { get; }                                                            // definitions made at start-up
}

public interface IAgentDefinitionSource          // asked for what was not registered at start-up
{
    ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct);
}
```

A definition registered at start-up wins, then the sources in the order they were added. A source promises what a durable run needs: a version never changes, and it answers after a restart on every instance (STA-16). The catalogue can hold several versions of one agent, so that a new build keeps the versions that still have runs to resume. Prism-RAG is a source: its assistants and canvas agents are stored in its database, not written in code (PLT-13).

### 2.3 Declarative definitions

An agent can also be defined in a file that refers to tools registered in code (EXT-4). Where Agent Framework's declarative agent format covers a definition, the package `PrismAI.Agents.Declarative` reads that format and adds none of its own. What the format does not cover — risk classes, approval rules and limits — is read from the configuration section `Prism:Agents:Agents:<name>`, so that a file stays valid for any other consumer of the format. The framework's package for declarative agents could not be verified at 1.28.0, because it is not among the packages on the build machine. If it is a preview at 1.29, `PrismAI.Agents.Declarative` ships as a preview too (PLT-4).

*Revised 2026-12-23 (WP-8.8):* Agent Framework's package for declarative agents, `Microsoft.Agents.AI.Declarative`, is a release candidate at 1.29 (1.29.0-rc1; it has had no stable release), so reading its format would make a package a preview. `PrismAI.Agents.Declarative` ships stable with what does not need it: `ConfigurationAgentDefinitionSource`, which reads the whole definition from `Prism:Agents:Agents:<name>` (instructions, description, version, model or route, fallback models, parameters, tools and context providers by the names code registered them under, limits from the deployment's defaults, approval rules), builds it with `AgentBuilder` and has it checked by the catalogue as any source's definition, each error naming its configuration key, and a misspelt key an error too. Reading the framework's format, with only risk classes, approval rules and limits from configuration, is left to a separate preview package when it is built (PLT-4; STATUS.md, section 4). The package references the core for the builder. A changed definition is a new version by its hash; a run in flight keeps its version through the catalogue, which holds every version it has resolved, in this process: after a restart a configuration that changed no longer answers for the old version, and such a run ends with `agent.version_unavailable` (STA-16 asks more of a source, and a source over configuration cannot give it). Guardrails are not named yet, since they do not exist (WP-2.8).

*Revised 2026-12-24 (WP-8.8's open note; STATUS.md, section 4):* a declared agent enables a provider's hosted tools with `Prism:Agents:Agents:<name>:HostedTools`, a list of kinds (`CodeInterpreter`, `WebSearch`), which the builder enables as code's `EnableHostedTool` does, so the hash is the same; the tenant's and the deployment's permission (`Prism:Agents:Tools:HostedTools`, no kind by default since R-4: a declared hosted tool is then never offered, whatever the tenant permits) and the model's offer are checked as for an agent built in code. A hosted MCP server, and the MCP and A2A registration forms of a declared agent's tools, have no configuration shape in this design: an entry `McpServer` is refused with its key, and such tools are registered in code (`AddNamedTool`, a tool provider).

### 2.4 What is checked when an agent is built

A definition is validated when the agent is built, not during a run (EXT-3). Every error names the setting and the fix, and all errors of one agent are reported together in an `AgentConfigurationException`.

| Check | Code |
|---|---|
| The model's provider is registered, and the model is known to it | `agent.model_unknown` |
| The model declares each capability that the definition needs: tools, structured output where the output mode is native, image input where the agent declares it (MDL-4) | `model.capability_missing` |
| A tool name is unique and valid, and its schema is one that the schema checker supports | `tool.invalid` |
| Every tool declares a risk class (TOOL-6) | `tool.risk_missing` |
| An approval rule names at least one approver; approval on expiry is allowed by the deployment | `approval.rule_invalid` |
| A limit is positive, finite and at or below the deployment's ceiling (AGT-4) | `limits.invalid` |
| A cost budget is set only for models that have a price (MDL-8) | `limits.cost_unpriced` |
| A code tool has a sandbox provider (SBX-11), and that provider meets the minimum isolation level (SBX-2) | `sandbox.unavailable`; `sandbox.isolation_too_low` |
| A handoff or a delegate names an agent that the catalogue holds | `agent.target_unknown` |
| An MCP server, a model and a tool are permitted by the deployment | `policy.not_permitted` |

Tenant policy is checked again when a run starts, because a tenant's settings can change after the agent was built.

*Revised 2026-12-23 (WP-1.1):* the code of a structured output whose schema is not that of an object is `configuration.invalid`. Not yet checked: a handoff's or a delegate's target (WP-7.2, WP-7.3), the deployment's permission of an MCP server, a model or a tool (WP-3.3), the sandbox's isolation level (WP-6.1) and approval on expiry (WP-4.8). Until a sandbox provider exists, every tool that needs one is refused with `sandbox.unavailable`.

*Revised 2026-12-24 (WP-7.2, WP-7.3; STATUS.md, section 4):* a handoff's and a delegate's target is checked when the host starts, against the registered definitions and the sources (`agent.target_unknown`, naming `Handoffs[i]` or `Delegates[i]`); a definition from a source is checked when it is found, except for its targets, whose absence fails the call that needs them. When the agent is built, a target must be a valid agent name, named once, never the agent itself for a handoff, and a delegate must have a description; each delegate and handoff is a tool of the definition (`delegate_to_<agent>`, `handoff_to_<agent>`), which `AgentBuilder.DelegateTo` and `HandOffTo` add.

## 3. An agent is a framework agent

### 3.1 `PrismAgent`

An agent built with Prism-Agents is an `AIAgent` (PLT-1). It can be put into an Agent Framework workflow, used as a tool of another agent, and placed behind the framework's hosting integrations. `IAgentCatalog` returns it, and it is registered as a keyed `AIAgent` service under the agent's name.

| `AIAgent` member | What `PrismAgent` does |
|---|---|
| `CreateSessionCoreAsync` | Returns a `PrismAgentSession : AgentSession` with a new session id, bound to the tenant that `ITenantResolver` resolves |
| `SerializeSessionCoreAsync`, `DeserializeSessionCoreAsync` | Serialise the session id, the tenant and the state bag. A session that is deserialised under another tenant is refused |
| `RunCoreAsync` | Starts a run through `IAgentRunner`, waits until it rests, and returns an `AgentResponse` |
| `RunCoreStreamingAsync` | Starts a run and turns its events into `AgentResponseUpdate`s: text, `TextReasoningContent`, `FunctionCallContent`, `FunctionResultContent`, `UsageContent` |
| `GetService` | Returns the `AgentDefinition`, and the framework's `AIAgentMetadata` |

A run that rests without ending is expressed in the framework's own terms, so that a caller written against Agent Framework needs to know nothing about Prism-Agents:

| The run rests | The response carries | The caller continues with |
|---|---|---|
| Completed | The answer and its usage | — |
| Waiting for approval | One `ToolApprovalRequestContent(requestId, toolCall)` for each call that waits | `RunAsync` on the same session with the matching `ToolApprovalResponseContent`s, made with `request.CreateResponse(approved, reason)` |
| Waiting for input | The question as text, and the request in `AdditionalProperties["prism.pending_request"]` | `RunAsync` on the same session; the message is the answer |
| Failed or cancelled | Nothing: `AgentRunFailedException` is thrown, with the error and the run id | — |

An approval decided this way is a decision by the caller, and it is accepted only where the caller is the decider. With the in-process host that is always so (HIL-11). Under a host that has an approval queue it is not: `Prism:Agents:Approvals:AllowCallerDecisions` is false there by default, the response says only that the run waits, and the decision comes from the queue (HIL-9). A deployment that turns the setting on does not go round the queue's rules. The caller's response is applied through the run host as a decision by `PrismRunOptions.Caller`, so the assignee check, the quorum and the separation from the requester apply to it as to any decision, and a response from someone the rule does not name is refused and audited (HIL-7).

`PrismRunOptions : AgentRunOptions` carries what a framework caller may want to set: the authenticated caller, an idempotency key, the user the run acts for, parameter overrides and limits.

*Revised 2026-12-23 (WP-1.12):* as built, `PrismAgent` (namespace `Prism.Agents.Framework`, public, made with `new PrismAgent(services, name[, version])`) is registered as a keyed `AIAgent` under its name by `AddAgent(name, …)` and `AddAgent(definition)`; an agent whose name is known only when the host starts (a factory, a source) is made with the constructor, and `IAgentCatalog` returns descriptors, not agents. `PrismAgentSession` (of `Prism.Agents.Framework`; the stepper's own session of `Prism.Agents.Runtime` is internal) holds the session's id, its tenant and the run that rests on it with the requests it waits for, and is serialised with the state bag. A session created with no caller to resolve a tenant from is bound by its first run; a run whose caller resolves another tenant is refused with `auth.forbidden`, and one with no tenant at all with `tenant.unresolved`. `RunCoreStreamingAsync` maps `content.delta` to `TextContent` and `reasoning.delta` to `TextReasoningContent`; the calls and results, which events carry only as identifiers and hashes, come from the step's committed messages when `step.completed` arrives (with the step's text where it came without deltas), and `UsageContent` comes last. The setting `AllowCallerDecisions` is not built: a host that declares `ApprovalQueue` takes no decision from the caller, and the response only says that the run waits; with the in-process host the response is applied as a decision of `TenantAdministration.Actor(PrismRunOptions.Caller)` through the host. The assignee check, the quorum and the separation from the requester join with WP-4.6 and WP-4.7.

### 3.2 Governing an agent that already exists

The run controls can be applied to an existing Agent Framework agent without rewriting it (PLT-9):

```csharp
AIAgent governed = existingAgent.AsBuilder()
    .UsePrismAgents(services, options => options.Name = "legacy-helper")
    .Build(services);
```

`UsePrismAgents` adds a `GovernedAgent : DelegatingAIAgent` and uses the framework's own extension points.

| Control | Extension point | Applies to |
|---|---|---|
| Tenant, admission, quotas, the run record, limits on time, cancellation, input and output guardrails, the audit of the run | The delegating agent | Any `AIAgent` |
| Tool policy, approval, tool-call guardrails, timeouts, result limits, the audit of each call | `AIAgentBuilder.Use(Func<AIAgent, FunctionInvocationContext, Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>>, CancellationToken, ValueTask<object?>>)` | Agents whose tools are invoked by the framework's function invocation |
| Budgets, usage and cost, retry and fallback, the step journal | `ChatClientAgentRunOptions.ChatClientFactory`, which decorates the agent's chat client for one run | `ChatClientAgent` only |

| Limit | Reason |
|---|---|
| An agent that is not a `ChatClientAgent` has no model-level controls: no step limit, no token or cost budget during the run, no retry, no fallback and no journal. The time limit, cancellation, the concurrency quota, the guardrails on input and output and the audit of the run still apply. Its tokens are counted from `AgentResponse.Usage` after each run, and charged to the tenant's quota then | There is no chat client to decorate |
| A governed agent runs under the in-process host only | Its loop is the framework's, in one piece, so there is no step at which to checkpoint |
| An approval waits in memory | As above |

An agent that needs durability is defined with `AddAgent`.

*Revised 2026-12-23 (WP-1.12):* `ChatClientAgentRunOptions.ChatClientFactory` decorates the agent's chat client above the agent's own function-invoking client: a decorator sees one call for a loop of several model calls (shown by a probe of this work package at Agent Framework 1.29.0). No control can sit between two model calls of an existing agent, so the third row of the first table does not hold. As built, `UsePrismAgents(services, configure)` adds `GovernedAgent : DelegatingAIAgent` (internal), and for a `ChatClientAgent` the function-invocation middleware; `GovernedAgentOptions` has `Name`, `MaxSteps`, `TimeLimit`, `ToolRisks` and `ToolTimeout`. Every governed agent has its tenant (from `PrismRunOptions.Caller`), the tenant's status, admission under the quota on concurrent runs, the run record (agent version `governed`), the time limit and cancellation. A governed run is journalled as one step, written when its loop has ended: T1 with the response and its calls, T3 and T4 for each call that ran (each with its audit record `tool.call`), T5 with the messages, the usage the response reports and the end; its tokens are counted then, for a `ChatClientAgent` as for any other. For a `ChatClientAgent` the middleware adds the step limit, counted in rounds of tool calls (the round that reaches it runs and sets `Terminate`; the run ends failed with `run.step_limit`), a risk class for each tool (`ToolRisks`; a tool without one is denied, TOOL-6), the tenant's tool policy and a timeout for each call; a denied call is answered to the model with the reason. `MaxSteps` or `ToolRisks` on an agent that is not a `ChatClientAgent` is refused when the agent is built, with the reason (`AgentConfigurationException`). Not built for a governed agent: budgets during the run, approval, guardrails, retry and fallback, and the audit of the run itself (WP-2.x, WP-3.8, WP-4.x). A governed run cannot be repeated by its idempotency key (`run.idempotency_conflict`), since its loop is not journalled step by step.

## 4. Starting a run

```csharp
public interface IAgentRunner
{
    ValueTask<RunHandle> StartAsync(RunRequest request, CancellationToken ct);
    ValueTask<RunResult> RunAsync(RunRequest request, CancellationToken ct);        // start, and wait for a terminal state
    ValueTask<RunHandle> AttachAsync(RunId run, CancellationToken ct);              // to a run that already exists
}

public sealed record RunRequest
{
    public required string Agent { get; init; }
    public string? AgentVersion { get; init; }                  // null: the current version
    public required IReadOnlyList<ChatMessage> Input { get; init; }
    public SessionId? Session { get; init; }                    // null: a new session
    public RunId? Run { get; init; }                            // null: generated
    public string? IdempotencyKey { get; init; }
    public ClaimsPrincipal? Caller { get; init; }               // the authenticated caller, as the host knows it: what the tenant resolver reads
    public RunPrincipal? User { get; init; }                    // the end user the run acts for
    public ModelParameters? Parameters { get; init; }           // overrides the agent's, field by field (MDL-7)
    public RunLimits? Limits { get; init; }                     // within the tenant's ceiling
    public RunStartMode Mode { get; init; } = RunStartMode.Interactive;
    public bool DryRun { get; init; }
    public IReadOnlyDictionary<string, string> UserTokens { get; init; } = new Dictionary<string, string>();   // such as the user's Prism-RAG token
}

public sealed class RunHandle
{
    public RunId Id { get; }
    public IAsyncEnumerable<RunEvent> Events { get; }                                           // from the start, or from a sequence
    public Task<RunResult> Completion { get; }
    public ValueTask DecideAsync(string requestId, ApprovalOutcome outcome, CancellationToken ct);
    public ValueTask AnswerAsync(string requestId, JsonElement answer, CancellationToken ct);
    public ValueTask CancelAsync(string? reason, CancellationToken ct);
}
```

*Revised 2026-12-23 (WP-1.8, WP-1.9):* as built, `IAgentRunner` also has `RunStreamingAsync`, which returns the run's events from its first, deltas included, and `AttachAsync` takes the tenant beside the run, since the host's own code knows it and no caller is resolved. `RunHandle` is made over the run host and a reader of the result; it has the run, its tenant and session, `Events`, `ReadEventsAsync` from a sequence, `Completion` and `WaitAsync`, `DecideAsync`, `AnswerAsync` (which names who answered) and `CancelAsync`.

`IAgentRunner` and `RunHandle` are for the host application's own code, which has already decided that its caller may start and steer this run. They check no permission, and `RunHandle` takes no caller. What a caller reaches from outside the host's code, over HTTP or from a console, goes through `IRunControl` and `IRunReader` (section 11), where every member takes the caller and checks a permission.

**Admission.** `StartAsync` does these in order, and refuses with a `RunRefusedException` that carries a stable code, whether a retry can succeed, and when:

| # | Step | Refusal |
|---|---|---|
| 1 | Resolve the tenant with `ITenantResolver`, from `RunRequest.Caller` (TEN-2) | `tenant.unresolved` |
| 2 | Read the tenant's status and the current version of its settings (TEN-5, TEN-8) | `tenant.suspended` |
| 3 | Resolve the agent version, and check that the tenant may use the agent, its models and its tools | `agent.unknown`, `policy.not_permitted` |
| 4 | Check the input: image and file parts need a model that accepts them (AGT-11) | `model.capability_missing` |
| 5 | Fix the limits: the agent's, lowered or raised by the request, never above the tenant's or the deployment's ceiling (AGT-4) | `limits.above_ceiling` |
| 6 | Create the run record, the session if it is new, and the input, in one transaction. The same transaction applies the quotas: concurrent runs, and the tokens and cost of the period (TEN-6) | `quota.exceeded`, naming the quota and the time to retry |
| 7 | Start the run on the run host. The run id is the host's idempotency key | `host.start_refused` |

*Revised 2026-12-23 (WP-1.6):* a tenant that has no record yet is admitted as active, with no settings of its own; a single-tenant host creates its tenant when it starts. Step 3's policy is the tenant's tool policy (an allow-list and a highest risk class) and Prism Gateway's answer for the tenant's models, where its catalogue is registered. In step 5 a request's limits replace the agent's whole, within the ceiling (the deployment's, narrowed by the tenant's), while an agent's own limits are narrowed to that ceiling.

**Idempotent start (AGT-14).** A second start with the same idempotency key in the same tenant returns the first run and starts nothing. The key is unique per tenant in the run store. The record keeps a hash of the first request; a second start with the same key and another agent or another input is refused with `run.idempotency_conflict`, because returning a run that answers a different question would be worse than an error.

**Status (AGT-12).**

![State diagram of a run: pending, running, waiting for approval, waiting for input, suspended, completed, failed and cancelled](images/run-status.svg)

*Figure 1. The status of a run.*

| Operation | Allowed in | Otherwise |
|---|---|---|
| Decide an approval | waiting for approval | `run.not_waiting` |
| Answer a question | waiting for input | `run.not_waiting` |
| Cancel | any status that is not terminal | `run.already_ended` |
| Suspend | pending, running, waiting | `run.already_ended` |
| Resume | suspended | `run.not_suspended` |
| Delete | completed, failed, cancelled | `run.not_ended` |

## 5. The step

### 5.1 Why the step is the unit

A step is one model call and the tool calls that its response requests. Everything a durable host needs happens at the edge of a step: a checkpoint (STA-1), a park for approval (STA-3), a pause at shutdown (STA-7), a suspension (TEN-8). A loop that ran to its end in one call would offer none of these edges.

The loop is the framework's, not Prism-Agents' (AGT-2, decision D1): the model is called, the tool calls it requests are executed, their results are returned to it, and this repeats until a terminal condition of section 6 is met. To give a host those edges, the loop is run **one step at a time**. Each step is one call of `RunAsync` on the inner `ChatClientAgent`. `FunctionInvokingChatClient` still does what it exists to do: it reads the function calls out of the response, invokes each through its `FunctionInvoker`, catches what they throw and builds the tool messages. It is stopped after the calls of one response by setting `FunctionInvocationContext.Terminate`, which is the member the framework provides for ending its loop from inside an invocation. The run host calls the next step ([08](08-run-hosting-and-human-in-the-loop.md)). The same code runs under both hosts, so an agent behaves the same in process and on Prism AI Workflow.

### 5.2 The inner agent

For each run the engine builds one `ChatClientAgent`, with `UseProvidedChatClientAsIs = true`, so that the chat client it is given is the whole pipeline and the framework adds no decorator of its own.

```
ChatClientAgent
  ChatHistoryProvider    StoredChatHistoryProvider       reads the session; hands new messages to the step commit
  AIContextProviders     JournalledContextProvider × n   each wraps one provider and records what it supplied
  chat client, outermost first:
    FunctionInvokingChatClient      the framework's loop; FunctionInvoker = the tool pipeline of document 06
    StepJournalChatClient           replays or records the model's response for this step, and screens its calls
    ContextStrategyChatClient       applies the IChatReducer, then checks the result (MEM-2, MEM-3)
    the model gateway               budget, fallback, usage and cost, retry, telemetry (document 05)
    the provider's IChatClient
```

| Framework option | Set to | Why |
|---|---|---|
| `ChatClientAgentOptions.UseProvidedChatClientAsIs` | true | The engine supplies the one `FunctionInvokingChatClient`. Prism-RAG's runtime had two in one call path; the extraction leaves one |
| `FunctionInvokingChatClient.FunctionInvoker` | The tool pipeline | Every call the model requests passes policy, approval and audit |
| `…AllowConcurrentInvocation` | The definition's setting | AGT-8 |
| `…MaximumIterationsPerRequest` | 1 | The client invokes the calls of one response only. It does not keep the client from asking the model once more, which is why the journal client refuses a second request (section 5.6) |
| `…IncludeDetailedErrors` | false | The model is told that a tool failed, not shown a stack trace |
| `…TerminateOnUnknownCalls` | false | A call to a tool the agent does not have is answered with an error result, as any failed call is |
| `ChatClientAgentOptions.RequirePerServiceCallChatHistoryPersistence` | false | A step is one service call, so history is already stored once per call |

### 5.3 What happens in a step

![Sequence of one step: the engine reads the journal, calls the model, records the response, screens the requested calls, executes them through the tool pipeline, records each result with its audit record, and commits the step](images/step-execution.svg)

*Figure 2. One step, with the five points at which it writes to the journal.*

1. **Read.** The stepper reads the journal view of the step: what is already recorded, and the run's counters. It checks the limits (section 6), the tenant's status, and cancellation.
2. **Assemble.** The inner agent reads the history and asks each context provider. A provider with the cadence `run` is asked at the first step; later steps read what it supplied from the journal ([07](07-context-memory-and-knowledge.md), section 4).
3. **Call the model.** `StepJournalChatClient` passes the request down. The gateway reserves budget, calls the provider, and settles the reservation with the usage reported. Each streamed update is forwarded as it arrives.
4. **Record the response (T1).** When the response is complete, the journal client screens each requested call: the before-call hooks, the allow-list, the validation of its arguments, the policy, the tool-call guardrails and the approval rules ([06](06-tools-and-guardrails.md), section 3). It writes the response, the calls and their verdicts in one transaction. From here on the model is never asked again for this step (STA-13).
5. **Wait, if a decision is needed.** If a call's verdict is "approval" and no decision is recorded, the step ends here with `StepOutcome.Wait`. Section 5.5 says how.
6. **Execute.** The function-invoking client invokes each call through the tool pipeline: read the verdict, validate the arguments again where an approver edited them, mark the call started where the tool can change state (T3), execute under its timeout and retry policy, limit the result, and record the result with its audit record (T4) (STA-14).
7. **Stop the loop.** The pipeline sets `Terminate` when it is handed the last call that it will see of the response, before it does anything that can fail. The client then returns the assistant message and the tool messages, and does not ask the model again. A response with no function call ends the loop by itself. Section 5.6 covers the cases in which nothing sets `Terminate`.
8. **Commit (T5).** One transaction writes the step, its messages, the usage, the quota counters and the run's counters ([02](02-domain-and-data-design.md), section 6).
9. **Decide what follows.** A response without function calls is the final answer: section 9 validates it, the output guardrails judge it, and the stepper returns `Finished`. Otherwise it returns `Continue`, unless a limit, a loop or a handoff says otherwise.

### 5.4 Replay

A step can be entered more than once: after a process stopped, after a lease was lost, after an approval was decided. The journal turns every re-entry into a continuation.

| What the journal holds for the step | What the re-entered step does |
|---|---|
| Nothing | Runs as above |
| A response | `StepJournalChatClient` returns the recorded response. The provider is not called; no budget is reserved; no usage is recorded |
| A call with a result | The tool pipeline returns the recorded result. The tool is not executed |
| A call marked started, with no result | The tool is executed again, with the same call id and a higher attempt number. This is the at-least-once case, and the call id is how a tool recognises it (STA-4) |
| A call with the verdict "deny", or a rejection | The pipeline returns the denial or the rejection as the result |
| A call that waits for a decision | The step waits again |
| A committed step | The stepper returns `Continue` without entering the inner agent |

A resumed run therefore executes the same calls with the same identifiers. Context providers are not asked twice, and hooks do not run twice: what they produced the first time is in the journal.

### 5.5 Waiting inside a step

When a call needs a decision that has not been made, nothing of the step may execute, and nothing may hold a thread. The tool pipeline handles this where the function-invoking client hands it the first call: it returns a marker as the result, sets `Terminate`, and records on the run context what the step waits for. In serial mode the client then invokes no further call of the response. In concurrent mode it hands the pipeline every call at once, and each returns the marker. The inner agent returns. The stepper discards the buffered messages, commits nothing, and returns `Wait` with the requests. The marker never reaches history, an event or the model.

When the answers arrive, the host advances the same step again. The journal client replays the response, the decisions are written (T2), and step 6 executes each call as its decision says.

If any call of a response waits, no call of that response executes until every decision is in, in serial and in concurrent mode alike. A model that asks for a refund and an email in one response may mean the email to follow the refund.

### 5.6 One step, not always one model call

Four cases make a step look different, and the journal covers each.

| Case | Behaviour |
|---|---|
| The response asks for a tool that the agent does not have | The function-invoking client answers that call itself, with a result that says the function was not found, and does not hand it to the pipeline. Screening has recorded the call as denied, so the journal and the audit trail hold it like any other. If the unknown call is the last of the response, or the only one, nothing sets `Terminate`, and the client asks for another response in the same segment |
| Nothing set `Terminate` | `StepJournalChatClient` passes one request to the model in each segment. A further request in the same segment is answered with an empty marker response, which ends the client's loop, and the model is not called. The stepper drops the marker, commits the step, and returns `Continue`. A step therefore ends at a checkpoint in every case (STA-1): `Terminate` is the short way out of the loop, and this is the barrier behind it |
| The output has to be repaired | The repair is another step (section 9) |
| A delegate is called | The delegate's steps are steps of a child run, with a journal of their own (section 10) |

*Revised 2026-12-24 (runtime fixes after wave 3; STATUS.md, section 4):* a call that the response marks `InformationalOnly` is not a call of the step: the function-invoking client never invokes it, so screening does not record it, and the commit leaves it out of the session where it has no result. A response whose calls are all informational is the final answer when it has text, and otherwise ends the run failed with `model.bad_response`.

### 5.7 What a tool receives

```csharp
namespace Prism.Agents.Tools;

public sealed class ToolContext                    // never shown to the model (TOOL-7)
{
    public TenantId Tenant { get; }
    public RunPrincipal? User { get; }             // the end user the run acts for
    public SessionId Session { get; }
    public RunId Run { get; }
    public string Agent { get; }
    public int Step { get; }
    public string CallId { get; }                  // the same on every attempt
    public string IdempotencyKey { get; }          // "<run id>:<step>:<call id>"
    public int Attempt { get; }                    // 1, or higher after a restart
    public bool DryRun { get; }
    public ILogger Logger { get; }
    public IServiceProvider Services { get; }
    public CancellationToken Cancellation { get; }
}
```

A tool method takes a `ToolContext` parameter when it wants one. The parameter is bound from `AIFunctionArguments.Context` and left out of the schema through `AIFunctionFactoryOptions.ConfigureParameterBinding`, so the model neither sees it nor can supply it.

*Revised 2026-12-23 (WP-2.1; STATUS.md, section 4):* `ToolContext` is a class of `Prism.Agents.Tools` with these members, `required` and `init`, and `ToolContext.From(arguments)` reads it from the context of a call's arguments, under the key `typeof(ToolContext)`. `ToolFunctions.Create` (and `ToolFunctions.Options` for a function made otherwise) configures the binding; a call made outside the pipeline has no context, and the binding refuses it. A run keeps the identifier of its user and nothing else of the request's `RunPrincipal`, so `User` carries the identifier, and is null for an anonymous run. The tool pipeline (`ToolCallPipeline`) is the one place that places the context and invokes the function.

## 6. Limits and budgets

Every run has finite limits. A developer can change them and cannot remove them by leaving them out, because none is nullable but the cost (AGT-4).

```csharp
public sealed record RunLimits
{
    public static RunLimits Default { get; } = new();
    public int MaxSteps { get; init; } = 25;
    public long MaxTokens { get; init; } = 200_000;                         // input and output, over the whole tree
    public decimal? MaxCost { get; init; }                                  // in the deployment's currency; null where no price is set
    public TimeSpan MaxActiveTime { get; init; } = TimeSpan.FromMinutes(10);
    public int MaxToolCallsPerStep { get; init; } = 16;
    public int MaxParallelToolCalls { get; init; } = 4;
    public int MaxDepth { get; init; } = 3;                                 // levels of delegation
    public int MaxAgents { get; init; } = 8;                                // agents in one tree
    public int RepeatedCallLimit { get; init; } = 3;                        // the same call, in a row
    public int MaxOutputRepairs { get; init; } = 2;
}
```

| Aspect | Design |
|---|---|
| Layers | The deployment sets a ceiling for every limit (`Prism:Agents:Limits:Ceiling`). A tenant's settings may lower a ceiling. An agent sets its own values, and a request may override them. Nothing may exceed the ceiling above it |
| The tree (ORC-4) | One `RunBudget` belongs to the root run and is shared by every run that it starts. Steps, tokens, cost, time and the number of agents are counted there. A delegate cannot spend what its parent has not got |
| Tokens | The gateway reserves the estimated prompt and the maximum output before a call, and settles with the reported usage. A reservation that the budget cannot cover ends the run before the call is made |
| Cost | Tokens times the price of the model that answered. A model without a price has an unknown cost, and a run with a cost budget cannot use it (section 2.4) |
| Time | `MaxActiveTime` counts the time a run spends running. The time it spends parked is not counted, or a run that waits a week for an approver would end the moment it resumed. The used time is stored with each step commit, so it holds across instances. A segment's cancellation is set to what remains |
| Repeated calls (AGT-15) | The run ends when the same tool is called with the same arguments `RepeatedCallLimit` times in a row. Arguments are compared in canonical form: JSON with sorted keys |
| A limit reached mid-step | The step in flight is cancelled; what it recorded stays in the journal; the run ends with the reason |

**How a run ends (AGT-3).**

| End reason | Status | Code |
|---|---|---|
| A final answer | completed | — |
| Step limit | failed | `run.step_limit` |
| Token budget | failed | `run.token_budget` |
| Cost budget | failed | `run.cost_budget` |
| Time limit | failed | `run.time_limit` |
| Repeated call | failed | `run.loop_detected` |
| Model failure, after retries and fallback | failed | `model.*` |
| A tool marked to end the run failed | failed | `tool.failed` |
| A guardrail blocked the input or the output | failed | `guardrail.blocked` |
| A hook vetoed the run or a model call | failed | `hook.vetoed` |
| Knowledge could not be reached, for an agent that requires it | failed | `knowledge.unavailable` |
| The output did not match its schema after the repairs | failed | `output.invalid` |
| The tenant's quota ran out during the run | failed | `quota.exhausted` |
| The agent version cannot be resolved | failed | `agent.version_unavailable` |
| An approval expired, under a rule that ends the run | failed | `approval.expired` |
| The run host gave up | failed | `host.retries_exhausted`, `host.lost` |
| Cancellation | cancelled | `run.cancelled` |

The run result states which one ended it. A failed run keeps everything it produced up to that point.

*Revised 2026-12-23 (WP-1.7):* as built, the stepper checks the limits before each step from what the run's committed steps wrote to its record (`RunBudget`: steps, tokens, cost, active time), so that no limit is kept in memory only; within a step the model chain's budget refuses a call it cannot cover, and the step's cancellation is set to the active time that remains. The step limit ends a run at the limit: a run of at most N steps takes N. Repeated calls are counted from the session's history, which the step reads anyway, before the model is asked again: the run whose last `RepeatedCallLimit` calls are one tool with one set of canonical arguments ends with `run.loop_detected` (the limit is positive, the owner's decision). A response may ask for at most `MaxToolCallsPerStep` calls: the calls beyond it are denied at screening, and the model is told why. A tool marked `ErrorsEndRun` that fails ends the run with `tool.failed`; its step is committed with the end when the call was the step's last, and otherwise its later calls do not run. `RunEnder` is the one place a run ends: a final answer and a step that ends the run with its calls settled are written by the step's commit; any other end is written once to the run record through the run store's projection, and a second end returns the first. The time of a model call whose response an earlier segment recorded, such as one that waited for an approval, is active time of the step; the time parked is not.

## 7. Events, streaming and the result

### 7.1 Events

A caller can receive a run as a stream of events (AGT-5). Every event names the agent that produced it and that agent's parent (ORC-6).

```csharp
namespace Prism.Agents.Runs;

public abstract record RunEvent
{
    public required string Id { get; init; }                // stable: "<run id>:<sequence>" for a stored event
    public required string Type { get; init; }              // the wire name below
    public required RunId Run { get; init; }
    public required RunId RootRun { get; init; }
    public RunId? ParentRun { get; init; }
    public required string Agent { get; init; }
    public string? ParentAgent { get; init; }
    public int? Step { get; init; }
    public long Sequence { get; init; }                     // 0 for a transient event
    public required DateTimeOffset At { get; init; }
    public int SchemaVersion { get; init; } = 1;
}
```

| Type | Carries | Stored |
|---|---|---|
| `run.started`, `run.resumed` | agent version, session | yes |
| `step.started`, `step.completed` | step index; on completion, the step's usage | yes |
| `content.delta`, `reasoning.delta` | text | no |
| `model.completed` | model, tokens, cost, latency, finish reason, attempts | yes |
| `context.supplied` | provider, the sources of each passage (CTX-7) | yes |
| `tool.started` | call id, tool, risk class, a hash of the arguments | yes |
| `tool.completed` | call id, outcome (succeeded, failed, denied, rejected), duration, whether the result was cut | yes |
| `guardrail.verdict` | guardrail, stage, verdict, reason | yes |
| `approval.requested`, `approval.decided`, `approval.expired` | request id, tool, approvers; the decision and who made it | yes |
| `input.requested`, `input.received` | request id, the question | yes |
| `handoff` | from, to, reason | yes |
| `delegation.started`, `delegation.completed` | the child run and its agent | yes |
| `run.suspended` | the status the run waits in | yes |
| `run.completed`, `run.failed`, `run.cancelled` | usage, cost, end reason; the error | yes |

The names that overlap with Prism-RAG's public run events are the same names, so a client of one reads the other (PLT-13). Tool arguments and results are in the journal, not in events: an event carries identifiers and hashes, so the event history of a run holds no content beyond what the content policy allows ([11](11-observability-hosting-and-operations.md), section 5).

`approval.requested` is the one event whose object can carry content. `ApprovalRequestedEvent.Request` is the `ApprovalRequestSpec` of [08](08-run-hosting-and-human-in-the-loop.md), section 4.1, with the full arguments (HIL-6). The in-process host delivers the event with it, to the caller who must decide. A durable host stores the event with the request's identifiers and a hash of the arguments, and a reader who may decide gets the full request from `IRunControl.GetApprovalRequestAsync` (section 11).

A stored event is delivered at least once. A step that is replayed emits the events of the calls it replays again, with the same identifiers, and a consumer drops what it has seen. Text deltas are transient: they are delivered live and never stored, and a replayed response emits none.

*Revised 2026-12-23 (WP-1.9):* as built, the events are in the namespace `Prism.Agents.Events` (plan 02 names it). `Type` is the wire name of each kind and `Id` is computed from the run and the sequence, which the host gives a stored event (design 08, section 1); `IsTransient` marks a delta. Built: `run.started`, `run.resumed`, `run.suspended`, one `RunEndedEvent` for `run.completed`, `run.failed` and `run.cancelled`, `step.started`, `step.completed`, `content.delta`, `reasoning.delta`, `model.completed`, `tool.started`, `tool.completed`, `approval.requested`, `approval.decided`, the types of `input.requested` and `input.received` (raised with WP-4.10), and a transient `events.dropped` that tells a reader of the in-process host's log of a gap. `context.supplied`, `guardrail.verdict`, `handoff`, `delegation.*` and `approval.expired` join with their work packages. *Revised 2026-12-24 (WP-7.2, WP-7.3):* `delegation.started` and `delegation.completed` (`DelegationStartedEvent`, `DelegationCompletedEvent`: the call, the child run and its agent; on completion the child's status, end reason and error code) and `handoff` (`HandoffEvent`) are built (sections 10.2 and 10.3). A segment emits what it did itself and nothing that an earlier segment of the step did: a replayed response emits no `model.completed`, a call whose result was recorded emits no tool event, and a denial is emitted once, by the segment that screened it, so a replayed step emits no duplicate of a stored event (plan 02, WP-1.9). `approval.requested` carries the request, the call and the tool until WP-4.6 gives it the approval request.

*Revised 2026-12-24 (feature gaps of WP-4.7 to 4.10):* `approval.escalated` (`ApprovalEscalatedEvent`: the request, who may now decide, the new expiry) joins the table's approval events, stored, emitted on both hosts ([08](08-run-hosting-and-human-in-the-loop.md), section 4.4); `input.requested` carries the question's expiry where it has a time limit.

### 7.2 The streaming path

A model's delta reaches the caller without being buffered by any layer (NFR-PERF-2).

| Stage | Behaviour |
|---|---|
| Gateway | Each decorator forwards an update before it does anything else with it. Retry and fallback act only before the first update of a response |
| `StepJournalChatClient` | Emits each update as a transient event through `IRunSegment.EmitAsync` the moment it arrives, forwards it, and keeps a copy. It records the response when the provider's stream ends, which is before the function-invoking client invokes anything |
| `FunctionInvokingChatClient`, `ChatClientAgent` | The framework's streaming paths. The function-invoking client passes on the text that precedes the first function call of a response, and holds back what follows it until the stream ends. That is why the events are emitted beneath it, and not from the agent's own stream |
| The stepper | Takes the step's messages from the agent's stream, and emits no delta from it |
| The in-process host | One bounded channel per reader, of 1,024 events. A reader that falls that far behind slows its own run and no other |

No stage waits for a whole response. One setting does, by an author's choice: an agent whose output guardrails release the answer only after their verdict holds the deltas of the final answer until then ([06](06-tools-and-guardrails.md), section 9). The budget for the path is 5 ms at the 95th percentile, measured from the arrival of an update at the provider's client to its delivery to the caller's enumerator ([13](13-test-strategy-and-quality-gates.md), section 9).

### 7.3 The result

```csharp
public sealed record RunResult
{
    public required RunId Run { get; init; }
    public required RunStatus Status { get; init; }
    public required RunEndReason EndReason { get; init; }
    public string? Output { get; init; }
    public JsonElement? StructuredOutput { get; init; }
    public required IReadOnlyList<ModelCallUsage> ModelCalls { get; init; }       // tokens and cost per model call
    public required UsageTotals Usage { get; init; }
    public decimal? EstimatedCost { get; init; }                                  // null when a model had no price
    public string? Currency { get; init; }
    public required IReadOnlyList<StepSources> Sources { get; init; }             // what was supplied at each step (CTX-7)
    public required IReadOnlyList<Citation> Citations { get; init; }              // (CTX-8)
    public AgentError? Error { get; init; }
    public required IAsyncEnumerable<RunEvent> Events { get; init; }              // the stored history, read on demand
}
```

*Revised 2026-12-23 (WP-1.9):* as built, `ModelCalls` is a list of `RunModelCall` (the step, the agent, the model, the attempts, whether it failed over, the finish reason, the usage as `StepUsage`, the start and end times), read from the journal; `Usage` is `UsageTotals`, with the calls that reported no tokens counted apart; `EstimatedCost` is null when any call had no cost. The result also has `Steps`, `ActiveTime` and `Messages`, the messages the run added. `Sources` and `Citations` join with WP-5.7. `RunResultBuilder` builds it from the record and the journal, so a result read later equals the one returned.

This is AGT-10. The history is read from the run host when it is enumerated, so a result is cheap to hold. What it holds depends on the host. A durable host returns every stored event of the run. The in-process host returns what its bounded log holds, for five minutes after the run has ended ([08](08-run-hosting-and-human-in-the-loop.md), section 2); a caller that needs every event of a long run in process reads the stream while the run is running. Text deltas are part of the history under neither host.

```csharp
public enum RunEndReason
{
    Completed, StepLimit, TokenBudget, CostBudget, TimeLimit, LoopDetected, ModelFailed, ToolFailed, GuardrailBlocked, OutputInvalid,
    HookVetoed, KnowledgeUnavailable, QuotaExhausted, AgentVersionUnavailable, ApprovalExpired, HostFailed, Cancelled
}
```

## 8. Hooks

A developer can register hooks before and after a run, a model call and a tool call. A hook can observe, change or veto the operation (AGT-9).

```csharp
namespace Prism.Agents.Hooks;

public interface IRunHook
{
    ValueTask<HookDecision<RunEdit>> BeforeRunAsync(RunHookContext context, CancellationToken ct);
    ValueTask<HookDecision<RunOutputEdit>> AfterRunAsync(RunHookContext context, RunResult result, CancellationToken ct);
}
public interface IModelCallHook
{
    ValueTask<HookDecision<ModelRequestEdit>> BeforeModelCallAsync(ModelCallHookContext context, CancellationToken ct);
    ValueTask<HookDecision<ModelResponseEdit>> AfterModelCallAsync(ModelCallHookContext context, ChatResponse response, CancellationToken ct);
}
public interface IToolCallHook
{
    ValueTask<HookDecision<ToolCallEdit>> BeforeToolCallAsync(ToolCallHookContext context, CancellationToken ct);
    ValueTask<HookDecision<ToolResultEdit>> AfterToolCallAsync(ToolCallHookContext context, ToolResult result, CancellationToken ct);
}

public readonly record struct HookDecision<TEdit>          // Continue, Change(edit) or Veto(reason)
```

| Hook | Runs | A change | A veto |
|---|---|---|---|
| Before run | After admission, before the input guardrails | Replaces the input | The run ends failed, `hook.vetoed` |
| After run | When the final answer has passed its schema, before the output guardrails and the last commit. For a run that ends without an answer the hook is called to observe, and its decision is ignored | Replaces the output; the output guardrails judge what the hook returned | The run ends failed, `hook.vetoed`, and the output is withheld |
| Before model call | After the limits are checked, before the gateway | Replaces messages or options; the request manifest records the change | The run ends failed |
| After model call | Before the response is recorded | Replaces the response; the journal holds what the hook returned | The run ends failed |
| Before tool call | At screening, before the policy | Replaces the arguments; the policy, the guardrails and the approver see the changed arguments | The call is not executed; the model receives the reason |
| After tool call | When the tool has returned, before the result is limited and recorded | Replaces the result | The model receives the reason in place of the result |

| Rule | Reason |
|---|---|
| A hook is an interface with two methods, not a delegate that wraps the operation | A tool call can be screened in one process and executed in another, days later. No delegate can wrap that |
| A hook cannot widen what policy allows | The before-call hook runs before the policy, so nothing it does escapes screening |
| What a hook produced is in the journal | A replayed step reads it and does not call the hook again |
| A hook that throws denies the operation | A check that cannot be evaluated never passes (SEC-9) |

Hooks are registered on an agent, or for every agent of a deployment. They run in registration order. Each change feeds the next hook.

*Revised 2026-12-24 (WP-1.10; STATUS.md, section 4):* as built. The types are in `Prism.Agents.Hooks` of the abstractions: the three interfaces above, `HookDecision<TEdit>` (`Continue`, `Change(edit)`, `Veto(reason)`; the default value continues), the edits `RunEdit`, `RunOutputEdit`, `ModelRequestEdit`, `ModelResponseEdit`, `ToolCallEdit` (arguments as JSON) and `ToolResultEdit`, the contexts `RunHookContext`, `ModelCallHookContext` and `ToolCallHookContext`, and `HookSet` on `AgentDefinition.Hooks`, with a time limit per hook (`HookSet.Timeout`, ten seconds by default, `AgentBuilder.WithHookTimeout`). The after-tool hook receives design 06 section 11's `ToolResult`. An agent's hooks are added with `AgentBuilder.AddHook`, and the deployment's with `PrismAgentsBuilder.AddHook` (registered in the container); the deployment's run first. Hooks run in registration order before an operation and in the reverse order after it, so that the first registered is the outermost. Where each runs: **before run** at the end of admission, before the run and its input are written, so that a change is the stored input and a retried start never asks again; a veto creates the run, ends it at once with `hook.vetoed`, and refuses the start (`RunRefusedException`), as a run the host refused to start is. **Model calls** in a chat client beneath `StepJournalChatClient`, present only for an agent with model-call hooks: a replayed step never reaches it, the journal records what the after-call hooks returned, the request manifest gains `"hooks"`, the hooks that changed the request, and a streamed call is gathered whole before the after-call hooks see it. **Before tool call** as a stage of screening, after the allow-list and before validation; its verdict is written at T1. **After tool call** in execution, before T4, on the result as the pipeline bounded and masked it (so that no hook is shown a credential the result policy removes); a veto records the call as failed with `hook.vetoed`. **After run** in the step's commit, after the schema check and before the output guardrails; a run that ends without an answer is observed through `RunEnder` (but for an end the run host decides, such as a cancellation). Hooks are not in the configuration hash.

## 9. Output, input and execution details

### 9.1 Structured output (AGT-7)

| Aspect | Design |
|---|---|
| Declaring | `WithOutput<T>()` derives a JSON Schema from the type; `WithOutput(schema)` takes one. `OutputMode` is `Native` or `Validated` |
| Asking | In `Native` mode the request carries `ChatResponseFormat.ForJsonSchema`, and the model must declare structured output. In `Validated` mode the schema is put into the instructions, and any model can be used |
| Validating | The final answer is parsed and checked against the schema in both modes. A provider's promise to follow a schema is not taken on trust |
| Repairing | An invalid answer starts another step. The model is sent its answer and the list of what is wrong, and asked for the corrected JSON alone. This repeats up to `MaxOutputRepairs` times, each time counting against the step limit and the budget |
| Giving up | The run ends failed with `output.invalid`. The last answer and its errors are in the result |

The schema checker is the one extracted from Prism-RAG. A schema that uses a keyword the checker does not support is refused when the agent is built, not ignored.

### 9.2 Image and file inputs (AGT-11)

Input parts are `DataContent` or `UriContent` of `Microsoft.Extensions.AI`. A model that does not declare image input is refused before the run starts (section 4). A part larger than 64 KiB is written to the file store, and the message keeps a reference; the bytes are loaded again when a model is called. History therefore never carries a document body. The bytes of a part are held in memory for the request that carries them to the model, so a part that goes to a model may not exceed `Prism:Agents:Files:MaxModelPartBytes` (20 MiB by default), and a larger one is refused before the run starts. `UriContent` is fetched by the provider, not by Prism-Agents, so it is allowed only where the tenant's policy says so.

*Revised 2026-12-24 (STATUS.md, section 4):* as built. At admission, after the before-run hooks and the input guardrails and before the run is created, every `DataContent` above 64 KiB is written to the file store (origin `Input`, owned by the run and its session, under `Prism:Agents:Files`' limits, whose refusal refuses the start), and the stored message keeps a `HostedFileContent` with the file's id, media type, name and size, marked with the property `prism.input_part`; a start that keeps no run of its own (the quota, another start's run, a failed creation) removes the files. The bytes are loaded again by `BudgetChatClient`, beneath the journal, the hooks and the context strategy, so the estimate, the gateway's check of the route's capabilities and the provider see the part as the caller gave it, on every step of every process and in later runs of the session; a file that is gone (removed with its run while its session lives on) reaches the model as a short text that says so. `UriContent` is allowed only when `TenantSettings.AllowUriInput` and the deployment's `Prism:Agents:Files:AllowUriInput` are both on (a switch that widens, design 09, section 2), both off by default; otherwise the start is refused with `policy.not_permitted`, after the capability check of the part.

### 9.3 Parallel tool calls (AGT-8)

| Aspect | Design |
|---|---|
| Asking for them | `ChatOptions.AllowMultipleToolCalls`, where the model supports it |
| Executing them | `FunctionInvokingChatClient.AllowConcurrentInvocation`, which the framework implements. Each result is matched to its call by the call id |
| The limit | A semaphore in the tool pipeline, sized by `MaxParallelToolCalls` and shared by the run |
| What may run together | Tools marked `ParallelSafe`. A read-only tool is so by default; a tool that changes state is not, and runs alone, in the order the model gave |

### 9.4 Cancellation (AGT-6)

`CancelAsync` reaches the run host, which marks the run and cancels the token of the segment that holds it. The gateway and the tool pipeline check the token before every call, so no further model or tool call is issued, and the calls in flight receive the signal. A tool that ignores it is abandoned at its timeout. What was recorded stays; the run ends cancelled.

### 9.5 Dry run (AGT-17)

A run started with `DryRun` executes read-only tools as usual. A tool classed as state-changing or destructive is not executed: the pipeline returns "not executed: dry run", with the call that would have been made, and records the call with that outcome. The model is told in its instructions that the run is a dry run. This is a Could, and is planned after 1.0.

*Revised 2026-12-24 (WP-1.11; STATUS.md, section 4):* as built, in 1.0. **Structured output** (`OutputContract`): a native contract falls to validated mode for a step whose route has a model that does not declare structured output, as a tenant's route at run time can differ from the one checked at start; the repair request is a user message of the step's commit, marked in the session (`AuthorAgent` `prism.output-repair`), so a resumed run counts the repairs it asked for; a model's fenced JSON is accepted. **Inputs** (`InputPartValidator`, at admission): a part above `Prism:Agents:Files:MaxModelPartBytes` is `file.limit_exceeded`, a media type outside `Prism:Agents:Files:AllowedMediaTypes` is `file.media_type_not_allowed`, an image or a file a model of the route cannot take is `model.capability_missing`; writing a part above 64 KiB to the file store and the tenant's policy on `UriContent` are not built. **Parallel calls**: with `MaxParallelToolCalls` above one the function-invoking client hands every call of a response at once, and the model is asked for several calls where every model of the route declares `ParallelToolCalls`; `ParallelToolGate` orders the calls of one response (a call of a tool that is not parallel-safe waits for every call before it, and every call after it waits for it), and the run's concurrency gate of document 06, section 4.4 bounds how many run. **Cancellation** is mapped by the run host (an `OperationCanceledException` with the run's cancellation requested ends it with `run.cancelled` through `RunEnder`), and the stepper takes no step with a cancelled token; a call that had started keeps its start (T3) and no result, which is what is known of it, since a result made up for a stop that a durable host will resume would keep the call from running again. **Dry run** (`DryRunMode`): a call not executed is recorded as completed with `{"status":"not executed: dry run","tool":…,"arguments":…}`, an audit record of outcome `not_executed` and `tool.completed` with the outcome `NotExecuted`; `RunResult.DryRun` and `RunEvent.DryRun` (every event of a dry run) mark the run.

## 10. Multi-agent orchestration

### 10.1 The tree

A run that starts another run is its parent. Every run names its root (`runs.root_run_id`, `parent_run_id`, `depth`).

| Rule | Detail |
|---|---|
| One budget (ORC-4) | Section 6. The timeout and cancellation are the root's: cancelling a root cancels every run beneath it |
| Finite shape (ORC-5) | `MaxDepth` (3) and `MaxAgents` (8) are checked when a child would start. A call that would exceed either is answered with an error result, and the parent goes on |
| Attribution (ORC-6) | Every event carries the run, the root, the parent, the agent and the parent's agent |
| A child's id is derived | From the parent's run id, the step and the call id. A parent that is replayed therefore finds the child it started, with the child's journal, instead of starting another |

*Revised 2026-12-24 (WP-7.1):* as built, a child reserves from what its parent has left (the parent's limit, less what it spent itself, from its journal, less what its other children hold) of tokens and cost, and its limits are that reservation, so its own budget enforces it; while it runs it holds the whole reservation, and once it has ended what its own tree spent, the rest returning to its parent. The root is the top, so no run obtains what the root has not got. The reservation is a conditional write on the root's record (`runs.tree_version`, moved on by the transaction that creates the child), so children that start at once cannot both spend what the tree has once, and nothing of the budget is kept in memory. Steps stay each run's own. Active time is the root's clock and is not summed over the tree: a child runs inside its parent's step, whose time is the parent's already, and a child's `MaxActiveTime` is what its parent has left when it starts. `MaxAgents` counts the runs of the tree, the root included. A child's events go through its parent's segment to the root's host, which stores them with the tree's under the root's sequence; each names its run, root, parent run, the parent's call (`RunEvent.ParentCallId`), its agent and the parent's agent. `RunHandle.Events` and `IAgentRunner.RunStreamingAsync` give the run's own events, `RunHandle.TreeEvents` the tree's. A run that ends with a descendant still in its tree ends that descendant cancelled, and a child whose parent is cancelled ends cancelled before its parent does. The refusals are `run.depth_limit` and `run.agent_limit`, and the budget's codes.

### 10.2 Delegation (ORC-2)

```csharp
agent.DelegateTo("researcher", description: "Finds and summarises sources for a question.");
```

A delegate is offered to the model as a tool, `delegate_to_<name>`, with one argument: the task. The call passes the tool pipeline like any other call, with the risk class of the most dangerous tool the delegate has. When it executes, the delegate runs as a child run: with its own instructions, tools and context, a session of its own that is not kept, and its own journal. Only its final output returns to the caller as the tool result.

A child's steps are committed to the child's own journal, each in one transaction, like any step. They are not checkpoints of the run host: the host records its checkpoint after the parent's step, which ends when the delegate has returned. If the process stops while a delegate runs, the parent's step is entered again, finds its delegate call started, and enters the child again, and the child goes on after its last committed step. No step of the child runs twice and no response is asked for twice, but a delegate holds its parent's segment for as long as it runs. A child run belongs to its root: it is listed, exported and deleted with it, and it has no status of its own in the run host ([08](08-run-hosting-and-human-in-the-loop.md), section 3.5).

A child that has to wait makes its parent wait. The child's step returns `Wait`; the parent's tool call returns the marker of section 5.5; the parent's step returns `Wait` with the child's requests. When they are answered, the parent's step is replayed, the delegate call is entered again, and the child continues from its own journal.

The framework's own `agent.AsAIFunction(…)` works for a `PrismAgent` too, as it does for any `AIAgent`. A Prism agent called that way from a foreign agent is a root run of its own, unless a run of Prism-Agents is already in progress on the calling context, in which case it joins that tree.

*Revised 2026-12-24 (WP-7.2; STATUS.md, section 4):* as built. `AgentBuilder.DelegateTo(agent, description)`, or `DelegateTo(DelegateBinding)`, fills `AgentDefinition.Delegates` and adds the tool `delegate_to_<agent>` (argument `task`) to the agent's tools, so that a call passes screening, approval, limits, execution and the audit trail through the tool pipeline like any call. Its risk class is the delegate's `Risk`, or, when that is not set, the class of the most dangerous tool its agent has, its own delegates included, which the catalogue derives from the registered definitions before it hashes the agent (destructive for an agent it does not hold); a read-only delegation is parallel-safe, so two in one response run side by side. Its time limit is 24 hours: the child is bounded by its own limits, reserved from its parent's, and by its parent's active time. The function (`DelegationExecutor`) starts the child through WP-7.1's `ChildRuns` (lineage, reservation, `MaxDepth`, `MaxAgents`), with the task, and with the caller's conversation as text before it where `PassConversation` says so, in a session of its own; emits `delegation.started` while the child has not begun; advances the child inside the calling step through the caller's segment; and emits `delegation.completed`. A child that completed gives its structured output, where it has one, or its output, bounded by the tool's result limit (`MaxResultBytes`); a child that failed or was cancelled, or a start that was refused, fails the call with the child's code and why (`FailureEndsRun` makes such a failure end the calling run). A child that waits makes the calling step wait with the child's requests, each naming its run (`PendingRequest.Run`): the request is answered on the run the host holds and read with `IRunControl.GetApprovalRequestAsync` on the child's run, and the answer reaches the child through the caller's segment when the calling step is entered again. A failure to create, start or advance the child (a write of its record or journal) fails the calling step, as a failed write of its own journal does, and records no result for the call; so does a child that is suspended or superseded. A delegation called from code or the sandbox rather than by the model is refused (`tool.not_available`). Joining a tree from `AsAIFunction` on a foreign agent is not built.

*Revised 2026-12-24 (feature gaps; STATUS.md, section 4):* joining a tree from `AsAIFunction` stays unbuilt for 1.0. Plan 08's WP-7.2 does not list it, ORC-2 and ORC-4 are met by `DelegateTo`, which puts a delegate under the tree's budget, limits, screening, approval and journal; and Agent Framework's `AsAIFunction` calls `RunAsync` with no view of the calling step, so the join needs an ambient step context across that boundary, with the child's identity derived from the call for replay, which is a change to the tool pipeline's invocation. An agent that wants a Prism agent as a tool within a run uses `DelegateTo`; a Prism agent called through `AsAIFunction` from inside a run is a root run of its own.

### 10.3 Handoff (ORC-1)

```csharp
agent.HandOffTo("billing", "technical-support");
```

Each permitted target is offered to the model as a tool, `handoff_to_<name>`, with one optional argument: a reason. When the call executes:

1. The tool result says that the conversation was handed over.
2. The step commit sets the run's active agent, and the session's.
3. From the next step, the stepper builds the inner agent from the target's definition: its instructions, its model, its tools. The history is the session's, so the target continues with everything that was said.
4. A `handoff` event records the change. The target can hand off only to the agents its own definition names.

A later run in the same session starts with the agent that holds the conversation, when the request names the agent that the session began with. A request that names another agent starts that agent, and the session follows it.

Agent Framework also offers handoff as a workflow orchestration (`AgentWorkflowBuilder.CreateHandoffBuilderWith`). Prism-Agents does not build on it for this requirement. In that orchestration each agent's whole turn is one node, so a turn gets one checkpoint and a tool-call approval inside it surfaces as a framework request with no approver rules. A handoff that is a tool call of the run keeps the step as the unit under both hosts. The orchestration stays available (section 10.4). ADR-015 records the choice.

Under the Prism AI Workflow host the gate declarations cover every agent a run can reach: a tool of the entry agent is declared as `tool:<name>`, and a tool of an agent reached by handoff or delegation as `tool:<agent>/<name>`.

*Revised 2026-12-24 (WP-7.3; STATUS.md, section 4):* as built. `AgentBuilder.HandOffTo(params string[] agents)` fills `AgentDefinition.Handoffs` and adds a read-only tool `handoff_to_<agent>` (argument `reason`, optional) for each, whose description says what the target does where the catalogue holds the target's `Description`. The tool's function (`HandoffExecutor`) refuses a target that is not registered, and one that would exceed `MaxAgents`, which counts the agents that have held the run's conversation (the one it started with, the one that holds it, the authors of its answers) besides the other runs of its tree, so a handoff back to an agent that held the conversation costs nothing more; otherwise it tells the model that the conversation was handed over. The call's result is recorded (T4), and the step's commit (T5) reads the step's last completed handoff from the journal and sets `active_agent` on the run and the session, so that a step entered again after a stop sets it as surely; the commit of a run's first step records the run's agent as the session's, so the session follows a run that a request started with another agent. The commit emits `handoff` (`HandoffEvent`: from, to, the call, the reason), named for the agent that made it; from the next step the run's events name the new agent. Two agents that hand off to each other cannot each hold the other's hash, so the configuration hash holds the targets' names (section 2.1 asks for their hashes). *Revised 2026-12-24 (runtime fixes after wave 3; STA-16):* the commit that sets `active_agent` also pins the target's version on the run (`runs.active_agent_version`, `RunRecord.ActiveAgentVersion`, a parameter of `commit_step` since `V0009`): the starting agent's is the run's `agent_version`, any other the version the catalogue holds for the target when the handoff is committed; from the next step the agent that holds the conversation is resolved at that version every time the run is entered, never migrated, and a pinned version that is no longer available ends the run with `agent.version_unavailable`. A record that pinned none (committed before `V0009`) resolves the target at its current version. What the target sees of earlier calls is its own definition's `HandoffHistory`: `DropHandoffCalls` (the default: the handoff calls and their results are left out), `KeepAll`, or `DropOtherAgentsToolCalls`; a call is always left out with its result, and nothing stored changes. A ping-pong is caught before the next model call (`HandoffLoop`): when the run's last `RepeatedCallLimit` tool calls are handoffs between the same two agents and nothing else, the run ends with `run.loop_detected`. A request that names the agent its session began with, and no version, starts the agent that holds the session's conversation, where it is still registered.

The framework's handoff orchestration (`AgentWorkflowBuilder.CreateHandoffBuilderWith`) accepts `PrismAgent` instances with no adapter code, and each agent's turn is a governed run (its own journal, limits, approvals and events). It offers its handoff functions in the run options of each turn, and a governed agent's tools are its definition's alone, so a `PrismAgent` in that orchestration never hands off through it: the governed handoff is the tool above (ADR-015).

### 10.4 Workflows of agents (ORC-3)

A developer composes agents and plain functions into a deterministic workflow with the framework's own `WorkflowBuilder`: edges for sequence and branch, a cycle for a loop, `AddFanOutEdge` and `AddFanInBarrierEdge` for parallel work. `AgentWorkflowBuilder.BuildSequential` and `BuildConcurrent` are shortcuts for two common shapes. Prism-Agents adds no builder of its own. A `PrismAgent` is an `AIAgent`, so it goes wherever the builder takes one.

| How the workflow is run | What it gets |
|---|---|
| As a business workflow on Prism AI Workflow, with each agent placed by `AgentNode` ([08](08-run-hosting-and-human-in-the-loop.md), section 7) | Durability at every node and every agent step, approvals in the queue, the workflow's own gates |
| As an agent: `workflow.AsAIAgent(…)`, registered with `AddWorkflowAgent`, governed as in section 3.2 | One root run under the in-process host. Every agent the workflow runs joins the tree, so one budget covers them all |

*Revised 2026-12-24 (WP-7.4):* `Workflow.AsAIAgent()` fails at Agent Framework 1.29 (the probe of WP-1.12), so `AddWorkflowAgent` is not built. In its place a workflow run with the framework's in-process execution can be given one tree: `AgentWorkflowTree.BeginAsync` creates a root run that stands for the workflow (its agent is the workflow's name, its limits the workflow's budget; it is never hosted, and while it runs it counts as one of the tenant's running root runs, its runs as none), and every governed run started while the tree is entered (`Enter()`) is a child of it, records the workflow as its parent and reserves from its budget as section 10.1 has it. Disposing the tree ends its root.

### 10.5 Agents in other processes (ORC-7)

An agent can call, and be called by, agents in other processes through the Agent-to-Agent protocol. The framework's packages for it are previews at 1.28.0, so the adapter is a separate package marked as a preview, `PrismAI.Agents.Protocols.A2A` (PLT-4). It maps a `PrismAgent` with the framework's `MapA2AJsonRpc` or `MapA2AHttpJson`, and wraps a remote agent as an `AIAgent` that can be a delegate. A remote delegate's destination passes the outbound guard, and its call passes the tool pipeline. *Revised 2026-12-24 (WP-7.5; the owner's decision, implementation/STATUS.md, section 4):* the framework's hosting package for the protocol brings `Microsoft.ML.Tokenizers`, which decision D14 forbids, so the adapter serves the protocol from its own SDK, `A2A.AspNetCore`, with `MapA2AJsonRpc` and `MapA2AHttpJson` of its own, each message a governed run; and a remote agent is a tool (`A2AAgentToolProvider`), not a delegate, since the tree's budget cannot see its spend: its cost limit is declared. This is a Could; the adapter arrives with the move of Prism-RAG's protocol adapters, after 1.0.

## 11. Reading, listing and controlling runs

```csharp
public interface IRunReader
{
    ValueTask<RunRecord?> GetAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct);                     // status from the run host
    ValueTask<Page<RunRecord>> ListAsync(ClaimsPrincipal caller, RunQuery query, CancellationToken ct);          // by session, status, agent and time
    ValueTask<RunResult?> GetResultAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct);
    IAsyncEnumerable<RunEvent> ReadEventsAsync(ClaimsPrincipal caller, RunId run, long afterSequence, bool follow, CancellationToken ct);
    ValueTask<StepInput> ReconstructStepAsync(ClaimsPrincipal caller, RunId run, int step, CancellationToken ct); // what the model was sent (OBS-6)
}
```

```csharp
public interface IRunControl                                    // what a caller outside the host's own code may ask of a run
{
    ValueTask<ApprovalRequestSpec?> GetApprovalRequestAsync(ClaimsPrincipal caller, RunId run, string requestId, CancellationToken ct);
    ValueTask<string> ProposeArgumentsAsync(ClaimsPrincipal caller, RunId run, string requestId, JsonElement arguments, CancellationToken ct);   // an approver's edit; returns its hash
    ValueTask DecideAsync(ClaimsPrincipal caller, RunId run, string requestId, ApprovalOutcome outcome, CancellationToken ct);
    ValueTask AnswerAsync(ClaimsPrincipal caller, RunId run, string requestId, JsonElement answer, CancellationToken ct);
    ValueTask CancelAsync(ClaimsPrincipal caller, RunId run, string? reason, CancellationToken ct);
    ValueTask SuspendAsync(ClaimsPrincipal caller, RunId run, string? reason, CancellationToken ct);
    ValueTask ResumeAsync(ClaimsPrincipal caller, RunId run, string? reason, CancellationToken ct);
    ValueTask<Stream> OpenFileAsync(ClaimsPrincipal caller, RunId run, FileId file, CancellationToken ct);
    ValueTask DeleteRunAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct);
    ValueTask DeleteSessionAsync(ClaimsPrincipal caller, SessionId session, CancellationToken ct);
}
```

| Aspect | Design |
|---|---|
| Tenant | Resolved from the caller. A run of another tenant is not found (AGT-13, TEN-3) |
| Control | Each member of `IRunControl` resolves the tenant from the caller, answers not found for a run of another tenant, checks its permission, audits a refusal, and only then calls the run host or a store: `approvals.decide` for the three approval members, `runs.answer`, `runs.cancel`, `runs.suspend` for suspend and resume, `runs.read_content` for a file, `data.delete` for the two deletions (SEC-10, ART-4). `IRunHost` takes a tenant and no caller, because it is a port: these services and the engine call it, and no outside caller does |
| Permission | `runs.read` for the record and the events. `runs.read_content` for the output, the messages, the arguments and results of tool calls, and a reconstructed step ([09](09-tenancy-security-and-audit.md), section 6) |
| One run | The status is read from the run host, the authority |
| A list | Read from the run records, in keyset pages of at most 200, newest first. The status in a list follows the host by the delay of the projection ([08](08-run-hosting-and-human-in-the-loop.md), section 3.6), and each row says when it was last projected |
| Across tenants | `IManagementReader`, with the permission `runs.read_all_tenants`, audited (TEN-14) |

*Revised 2026-12-24 (WP-8.3):* `ReconstructStepAsync(caller, run, stepIndex, ct)` returns `StepReconstruction` of `Prism.Agents.Runs`, or null for a step with no recorded response ([11](11-observability-hosting-and-operations.md), section 6).

*Revised 2026-12-23 (WP-1.13):* as built, `IRunReader` and `IRunControl` are in the namespace `Prism.Agents`, registered with `TryAdd` and implemented by `RunReader` and `RunControl` of `Prism.Agents.Management`. `IRunReader` also has `ReadStepsAsync` and `ReadToolCallsAsync` (the journal's steps and calls), and `ReconstructStepAsync` is declared with WP-8.3, which defines its result. `GetAsync` and `GetResultAsync` return null for a run of another tenant as for one that does not exist; the other members throw `run.not_found`, worded alike for both. Without `runs.read_content` a caller reads the record without its output, the result without its output and messages, steps and calls with JSON `null` for the response, the arguments and the result (their hashes kept), and events without `content.delta`, `reasoning.delta` and the question of `input.requested`. The status of one run is resolved by `RunStatusResolver`: a terminal record stands; a host that holds the run gives its status, and the projection is stale when the two differ; a host that no longer holds a run that has not ended leaves the record's status. `IRunControl.GetApprovalRequestAsync` returns the host's `PendingRequest` until WP-4.6 brings `ApprovalRequestSpec` (*revised 2026-12-24 (WP-4.6): it returns the spec, built from the journal, with the arguments left out for a caller without `runs.read_content`; `ApprovalRequestedEvent` carries the request id, the tool, the approvers and the expiry, and no argument, on both hosts*); `ProposeArgumentsAsync` checks the arguments against the tool's schema and returns the SHA-256 of their canonical JSON, and stores nothing yet (keeping it with the call joins WP-4.6 and WP-4.1); `OpenFileAsync`, `DeleteRunAsync` and `DeleteSessionAsync` join with the work packages of files and erasure. A decision or an answer is recorded as the caller's, whatever the outcome names. Each operation on a run in each status:

| Operation | Pending, running, waiting or suspended | Ended |
|---|---|---|
| Cancel | Allowed; a second is a no-op. A run whose host no longer holds it is ended `Cancelled` on its record | `run.already_ended` |
| Suspend | Allowed, from the next step (a waiting run suspends once its step ends); a second is a no-op. `CapabilityNotSupportedException` on a host without `OperatorSuspend` | `run.already_ended` |
| Resume | Allowed when suspended or a suspension is requested; otherwise `run.not_suspended` | `run.already_ended` |
| Decide, answer, propose | Allowed while the run waits for that request; a request of the other kind, or none, is `run.not_waiting`; a second answer to one request is a no-op | `run.already_ended` |

*Revised 2026-12-24 (WP-8.4):* `IRunControl.OpenFileAsync(caller, run, file, ct)` is built and returns a `RunFile` (the file's record and its content, verified as it is read), or null when the run has no such file: a file of another run of the tenant is not the run's. It needs `runs.read_content` on the run. Deleting a run or a session is `ITenantAdministration`'s (WP-3.10), not `IRunControl`'s.

The permission check is `IPermissionAuthorizer` (design 09, section 6), built with this work package with `Permissions`, `ResourceRef` and the internal `AuthorizationGate`; the authorizer Prism-Agents registers grants nothing.

## 12. The framework surface this design relies on

The probe project compiles and runs against the pinned version, and fails the build when one of these has changed (PLT-8). It starts from Prism-RAG's probe of 25 tests, which has no reference to Prism-RAG, and adds the members marked with an asterisk.

| Package | Members |
|---|---|
| `Microsoft.Agents.AI.Abstractions` | `AIAgent` (`RunAsync`, `RunStreamingAsync`, `CreateSessionAsync`, `SerializeSessionAsync`, `DeserializeSessionAsync`, the five protected `…CoreAsync` members, `GetService`), `AgentSession.StateBag`, `AgentResponse`, `AgentResponseUpdate`, `AgentRunOptions`, `AIContextProvider` (`ProvideAIContextAsync`, `StoreAIContextAsync`, `InvokingContext`, `InvokedContext`), `AIContext`, `ChatHistoryProvider` (`ProvideChatHistoryAsync`, `StoreChatHistoryAsync`), `DelegatingAIAgent`, `AIAgentMetadata`* |
| `Microsoft.Agents.AI` | `ChatClientAgent`, `ChatClientAgentOptions` (`ChatOptions`, `ChatHistoryProvider`, `AIContextProviders`, `UseProvidedChatClientAsIs`*), `ChatClientAgentRunOptions.ChatClientFactory`*, `AsAIAgent`, `AsBuilder`, `AIAgentBuilder.Use` (run middleware, and the function-invocation overload*), `UseOpenTelemetry`, `OpenTelemetryAgent.EnableSensitiveData`*, `AsAIFunction`, the compaction strategies and `AsChatReducer`* |
| `Microsoft.Agents.AI.Workflows` | `WorkflowBuilder`, `Executor<,>`, `IWorkflowContext` (`SendMessageAsync`, `YieldOutputAsync`, `AddEventAsync`, `RequestHaltAsync`), `RequestPort.Create<,>`, `ExecutorBinding`, `InProcessExecution`, `StreamingRun`, `CheckpointManager.CreateJson`, `ICheckpointStore<>`, `AgentWorkflowBuilder` |
| `Microsoft.Extensions.AI` | `IChatClient`, `DelegatingChatClient`, `ChatClientBuilder`, `FunctionInvokingChatClient` (`FunctionInvoker`*, `AllowConcurrentInvocation`*, `MaximumIterationsPerRequest`, `IncludeDetailedErrors`*, `TerminateOnUnknownCalls`*), `FunctionInvocationContext` (`Terminate`*, `FunctionCallIndex`*, `FunctionCount`*, `CallContent`*, `Arguments`*), `AIFunction`, `AIFunctionFactory`, `AIFunctionFactoryOptions.ConfigureParameterBinding`*, `AIFunctionArguments.Context`*, `ChatOptions`, `ChatResponseFormat.ForJsonSchema`, `IChatReducer`*, `ToolApprovalRequestContent`*, `ToolApprovalResponseContent`*, `FunctionCallContent`, `FunctionResultContent`, `TextReasoningContent`, `UsageDetails` |

The probe also pins behaviours, because the design of section 5 rests on them. Each row below was run against `Microsoft.Extensions.AI` 11.0.1 and Agent Framework 1.28.0 while this design was written, in serial and concurrent invocation, streaming and not, and held. The probe project repeats them on every build, and first of all at 1.29. The program that ran them is in [`tests/Prism.Agents.FrameworkProbe`](../../../products/Prism-Agents/tests/Prism.Agents.FrameworkProbe/README.md), with the output of its run.

| # | Behaviour | Why it matters |
|---|---|---|
| B1 | Setting `Terminate` on the last call of a response makes the function-invoking client return after that response's calls, in serial and in concurrent mode, streaming and not | Section 5.1 |
| B2 | In serial mode a call that sets `Terminate` is the last one invoked | Section 5.5 |
| B3 | With `UseProvidedChatClientAsIs`, the agent adds no function-invoking client of its own | Section 5.2 |
| B4 | `RunAsync` with no new message continues from the history, and a history that ends with tool results is accepted | Every step after the first |
| B5 | In streaming mode the function-invoking client invokes nothing before the inner stream has ended | STA-13: the response is recorded before any call executes |
| B6 | A call to a function that is not among the tools is answered by the client itself, with a result that says it was not found. The invoker is not called for it, and `FunctionCount` counts it | Section 5.6 |
| B7 | When nothing set `Terminate`, the client asks for another response, with no tools in its options, although `MaximumIterationsPerRequest` is 1. A response to that request with no function call ends the loop | Section 5.6: the journal client's barrier |
| B8 | An invoker that throws before it has set `Terminate` does not end the loop. One that set it first does | Section 5.3, step 7 |
| B9 | In a streamed response the client passes on the text that precedes the first function call, and holds back what follows until the stream ends | Section 7.2 |
| B10 | A call that was invoked is marked `InformationalOnly` in the message that is returned and stored. The OpenAI client still sends such a call in a later request; `TCK-MODEL` checks it for every provider | The history of every later step |
| B11 | A result of null from the invoker is replaced by a text of the client's own, and a returned `FunctionResultContent` with the call's id is used as it is | The tool pipeline never returns null |

Three more were found by Prism-RAG's probe at 1.28.0 and are kept: the compaction types raise the diagnostic `MAAI001`; an executor may yield only the output types it declared; and workflow state is private to the executor that wrote it unless a scope is named.
