# 08 — Run Hosting and Human in the Loop

A run host keeps a run alive: it starts the run, records a checkpoint after each step, parks the run while it waits for a person, and resumes it after a failure. Prism-Agents defines the port and ships two hosts (decision D11). It builds no durable run engine: durable runs, and the approvals they wait for, are Prism AI Workflow's.

This document specifies the port, the two hosts, how a tool-call approval and a question to the user park and resume a run, and what Prism AI Workflow must still provide. It satisfies sections 7.7, 7.9 and 7.18 of the requirements.

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

Prism AI Workflow's type and member names were read from its source at commit `1a52965` (package version 1.0.0, not yet released, which is Prism Flowline 1.1.1 under its new name). A statement marked *read, not run* comes from reading a code path that no test of that repository exercises. The probe of section 6 settles each of them before the host is built.

## 1. The port

The port is two interfaces. One is what an application asks of a host. The other is what a host asks of the engine. A host never interprets a step, and the engine never knows which host drives it (STA-10).

```csharp
namespace Prism.Agents.Runs;

// What an application asks of a run host.
public interface IRunHost
{
    RunHostDescriptor Descriptor { get; }                                   // id, whether it is durable, capabilities

    ValueTask<RunHostStart> StartAsync(RunHostStartRequest request, CancellationToken ct);
    ValueTask AnswerAsync(TenantId tenant, RunId run, RequestAnswer answer, CancellationToken ct);   // resumes a parked run; idempotent on the request id
    ValueTask CancelAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct);
    ValueTask SuspendAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct);         // an operator's pause; takes effect at the next step
    ValueTask ResumeAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct);          // ends a suspension
    ValueTask<RunHostState?> GetStateAsync(TenantId tenant, RunId run, CancellationToken ct);         // null for a run the tenant does not own
    IAsyncEnumerable<RunHostEvent> ReadEventsAsync(TenantId tenant, RunId run, long afterSequence, bool follow, CancellationToken ct);
    ValueTask EraseAsync(TenantId tenant, RunId run, CancellationToken ct);                           // removes what the host holds for the run (MEM-6)
    ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct);                                // removes what the host holds for a tenant that is being deleted (TEN-8)
}

// What a run host asks of the engine. Implemented by Prism.Agents, never by a host.
public interface IRunStepper
{
    ValueTask<StepOutcome> AdvanceAsync(RunCursor cursor, IRunSegment segment, CancellationToken ct);
}

public sealed record RunCursor(RunId Run, TenantId Tenant, int Step, int FormatVersion);

public abstract record StepOutcome
{
    public sealed record Continue(RunCursor Next) : StepOutcome;                                        // the step is committed: checkpoint, then advance again
    public sealed record Wait(RunCursor Resume, IReadOnlyList<PendingRequest> Requests) : StepOutcome;   // park until every request has an answer
    public sealed record Suspend(RunCursor Resume, string Reason) : StepOutcome;                         // stop here until the run is resumed
    public sealed record Finished(RunCompletion Completion) : StepOutcome;                               // completed, failed or cancelled; final
}

// What a host lends the engine for as long as it holds the run.
public interface IRunSegment
{
    string HostInstance { get; }                                            // the process that holds the run, for traces and logs
    bool StopRequested { get; }                                             // shutdown or suspension: finish this step and start no other
    IReadOnlyList<RequestAnswer> Answers { get; }                           // the answers to the requests of the Wait that this segment resumes
    ValueTask EmitAsync(RunEvent @event, CancellationToken ct);             // a durable host stores an event before it delivers it; deltas are never stored
}

public sealed record PendingRequest(string RequestId, PendingRequestKind Kind, ApprovalRequestSpec? Approval, InputRequestSpec? Input);
public enum PendingRequestKind { Approval, Input }

public sealed record RequestAnswer(string RequestId, ApprovalOutcome? Approval, JsonElement? Input, string AnsweredBy, DateTimeOffset AnsweredAt);

public sealed record RunHostStartRequest(RunId Run, TenantId Tenant, AgentRef Agent, string? InitiatedBy, RunStartMode Mode, string? TraceParent);
public enum RunStartMode { Interactive, Detached }                          // Interactive: begin at once on the instance that accepted the start
public sealed record RunHostStart(bool Duplicate, string HostReference);    // a second start with the same run id changes nothing

public sealed record RunHostState(RunId Run, RunStatus Status, DateTimeOffset StatusAt, string HostReference,
    long LastSequence, IReadOnlyList<PendingRequest> Pending);
public sealed record RunHostEvent(RunId Run, long Sequence, DateTimeOffset At, RunEvent Event);

public sealed record RunHostDescriptor(string Id, bool Durable, RunHostCapabilities Capabilities);
[Flags] public enum RunHostCapabilities
{
    None = 0,
    ApprovalQueue = 1,          // approvals are stored, listed and decided through the host's own interface
    ApproverRules = 2,          // assignees, quorum and expiry are enforced by the host
    TenantApprovalPolicy = 4,   // a tenant can tighten approval policy in the host, without a redeploy
    OperatorSuspend = 8,
    Erase = 16
}
```

| Rule | Detail |
|---|---|
| Parking is an outcome, not a call | The engine returns `Wait`. The host raises each request in its own way and releases whatever it holds. Nothing in the engine waits. |
| The cursor is all a host checkpoints | Run, tenant, step and format version. Message content, tool results and counters live in the stores of Prism-Agents ([02](02-domain-and-data-design.md), section 6). A checkpoint is therefore a few hundred bytes. |
| A step is safe to advance twice | `AdvanceAsync` with a cursor whose step is already committed returns `Continue` at once and does nothing else. A host may therefore repeat a step after any failure of its own (STA-2). |
| `Finished` is final | A host never retries a run whose step returned `Finished`, whatever the completion says (STA-15). |
| Every call names the tenant | A run of another tenant is, to a host, a run that does not exist (TEN-3). `StartAsync` carries the tenant in its request. |
| Events are sequenced by the host | A durable host gives each stored event a gap-free sequence per run, and delivers nothing it has not stored. Text deltas are the exception: they are delivered live and never stored. |

The answers to requirement STA-10's verbs: *starting* is `StartAsync`; *parking* is the host's response to `Wait`; *resuming* is `AnswerAsync` for a parked run and `ResumeAsync` for a suspended one; *cancelling* is `CancelAsync`; *status* is `GetStateAsync`; *events* are `ReadEventsAsync`.

Both hosts pass one conformance suite, `TCK-RUNHOST` (section 8).

## 2. The in-process host

`InProcessRunHost` is in the core package. It needs no service, and it gives no durability (STA-11, DX-1).

| Aspect | Design |
|---|---|
| Execution | `StartAsync` begins a task that calls `IRunStepper.AdvanceAsync` in a loop until it returns `Finished`. No thread is blocked while a model or a tool is awaited (NFR-PERF-3). |
| State | A dictionary of runs in memory: status, cursor, pending requests, and a bounded event log (10,000 events a run by default, `Prism:Agents:RunHost:InProcess:EventLogCapacity`). A finished run's entry is kept for five minutes so that a late reader can still replay it, then dropped. |
| Parking | On `Wait`, the host emits `approval.requested` or `input.requested`, sets the status, and awaits a completion source for each request. The task holds no thread. The requests do not survive a restart (HIL-11). |
| Answers | `AnswerAsync` completes the source. A second answer to the same request is ignored. An answer to a run that is not waiting is refused with `run.not_waiting` (AGT-12). |
| Expiry | A request with a time limit is rejected when the limit passes, on the host's `TimeProvider`. The action on expiry is reject, never approve (HIL-5). |
| Cancellation | Cancels the run's token. The step in flight observes it, and the stepper returns `Finished` with the status cancelled (AGT-6). |
| Suspension | `SuspendAsync` sets `StopRequested`. The loop stops after the step in flight and waits for `ResumeAsync`. A step that returns `Suspend`, because its tenant is suspended, stops the loop the same way. |
| Shutdown | On `IHostApplicationLifetime.ApplicationStopping` the host starts no new step and cancels the step in flight at the shutdown deadline. Its runs are lost: that is what "no durability" means, and the host's descriptor says so (`Durable = false`). |
| Capabilities | `OperatorSuspend`. Not `ApprovalQueue`, `ApproverRules` or `TenantApprovalPolicy`: the caller decides approvals, and the host records who the caller said decided (section 4.7). |

The in-process host works with either set of stores. With the PostgreSQL stores a finished run and its journal are durable, but a run in flight when the process stops is not resumed. Its record is marked failed with the reason `host.lost` by the start-up sweep of the next process to use the same database.

## 3. The Prism AI Workflow host

`PrismWorkflowRunHost` is in the package `PrismAI.Agents.PrismWorkflow`, so that the core does not depend on Prism AI Workflow (STA-11, EXT-2). Each run is one Prism AI Workflow instance. Prism AI Workflow then owns the lease, the checkpoints, the wait and the resumption.

![The workflow graph of an agent run on Prism AI Workflow: start, a turn node that loops once per step, two request ports on which the run parks, a finish node, and gate declarations per tool](images/run-graph-prism-workflow.svg)

*Figure 1. An agent run as a Prism AI Workflow instance.*

### 3.1 Embedding

```csharp
builder.Services
    .AddPrismAgents(builder.Configuration)
    .AddPostgreSqlStores()                              // PrismAI.Agents.Stores.PostgreSql
    .UsePrismWorkflowHost(host => host                  // PrismAI.Agents.PrismWorkflow
        .ConfigureServices(services => services         // Prism AI Workflow's stores and messaging, on the same database
            .AddPostgreSqlStores(connectionString)      //   PrismAI.Workflow.Stores.PostgreSql
            .AddPostgreSqlMessaging(connectionString))  //   PrismAI.Workflow.Messaging.PostgreSql
        .RunBackgroundServices(RunHostRole.All));       // or .Starter / .Worker for processes with roles
```

| Step | What `UsePrismWorkflowHost` does | Why |
|---|---|---|
| 1 | Runs `ConfigureServices`, which registers the stores and the messaging adapter, before anything else | `AddWorkflowHost` registers every service with `TryAddSingleton`, so a registration made first wins |
| 2 | Calls `AddWorkflowHost(configuration)` unless the application has done so | An application that runs business workflows of its own shares one runtime, one dispatcher and one approval queue with its agents |
| 3 | Adds `AgentRunWorkflowSource` with `AddWorkflowSource` | Agent versions are resolved when asked for, not registered at start-up (section 3.9) |
| 4 | Replaces `IAuditStore` by `SuiteAuditStore` | Prism AI Workflow's control and approval actions land in the one audit trail ([09](09-tenancy-security-and-audit.md), section 8) |
| 5 | Decorates `INotificationSink` with `RunEventObserver` | The decision bridge of section 4.2 and the run projection of section 3.6 see every event the instance stores |
| 6 | Calls `AddBackgroundServices(select)` by role | `Worker`: dispatcher and approval expiry. `Starter`: none. Prism AI Workflow's `Retention` service is left off; section 5 says why |
| 7 | Registers `PrismWorkflowRunHost` as `IRunHost`, and `GatePolicyOverrides` as `IApprovalPolicyOverrides` | Section 4.5 |

The host maps no route. `MapWorkflowApi` is never called by Prism-Agents, so Prism AI Workflow's HTTP interface and its control plane are not exposed (STA-17). An application that wants them maps them itself, behind its own authorisation: the routes that take an instance id or an approval id check no tenant. The server package of [11](11-observability-hosting-and-operations.md), section 9 does this mapping with a tenant filter.

`PrismAI.Workflow` references the ASP.NET Core shared framework. A host process that uses this package therefore needs that framework installed, even when it serves no HTTP.

### 3.2 How a run maps onto an instance

| Prism-Agents | Prism AI Workflow | Note |
|---|---|---|
| Run id | The `idempotencyKey` argument of `IInstanceLauncher.StartAsync`, and `StartInstanceRequest.CorrelationId` | STA-12. The launcher assigns the instance id itself; it is kept as `runs.host_ref` |
| Tenant | The `tenantId` argument | The instance, its events, requests and approvals carry it |
| Agent name and version | Workflow name `agent.<name>` and workflow version | One workflow per agent version |
| Run cursor | `StartInstanceRequest.Context`, a `JsonElement` that holds an `AgentRunContext` | Bound to the definition's `ContextType`; a null context is refused |
| Interactive start | `ClaimImmediately = true` | The instance that accepted the start claims it at once, without waiting for a dispatcher poll |
| Host retries | `StartInstanceRequest.MaxAttempts` | Default 3, `Prism:Agents:RunHost:PrismWorkflow:MaxAttempts` |
| Status | `WorkflowInstance.Status` | Section 3.5 |

**Start.** `IAgentRunner` writes the run record and the input before it calls the host ([04](04-agent-runtime.md), section 4). The host then:

1. Calls `IInstanceLauncher.StartAsync("agent.<name>", version, request, tenant, runId, ct)`.
2. On `Accepted` or `Duplicate`, stores the instance id in the run record and returns it. A duplicate is a success: a second start with the same run id returns the first instance and starts nothing.
3. On `UnknownWorkflow`, fails the run with `agent.version_unavailable`. On `InvalidContext`, with `host.start_refused`.
4. Catches the store's unique-key violation, which two concurrent starts with one key can raise because the launcher does not, and reads the instance back with `IInstanceStore.FindByIdempotencyKeyAsync(tenant, runId)`.

A process can stop between the run record and the instance. A sweep finds run records that have been `pending` without a host reference for longer than 30 seconds, and starts them again. Like the other sweeps it runs on one worker at a time, under an advisory lock ([11](11-observability-hosting-and-operations.md), section 11). The start is idempotent, so a second sweep at the same moment would do no harm.

### 3.3 The run graph

`AgentRunWorkflow : IWorkflowDefinition<AgentRunContext, AgentRunOutcome>, INotifyingWorkflow` builds the same graph for every agent version. Only the gate declarations differ.

| Node | Type | Bound with | Role |
|---|---|---|---|
| `start` | `RunStartExecutor : HostExecutor<AgentRunContext, TurnSignal>` | `Node` | Turns the context into the first signal |
| `turn` | `AgentTurnExecutor : HostExecutor<TurnSignal, TurnSignal>` | `Node`, no gate | Calls `IRunStepper.AdvanceAsync` once and maps the outcome to the next signal |
| `decisions` | `RequestPort.Create<TurnSignal, TurnSignal>("decisions")` | `RawNode` | Parks the run until the approvals of a step are decided |
| `input` | `RequestPort.Create<TurnSignal, TurnSignal>("input")` | `RawNode` | Parks the run until the user answers a question |
| `finish` | `RunFinishExecutor : HostExecutor<TurnSignal, AgentRunOutcome>` | `Node` | Yields the outcome as the workflow's output |
| `tool:<name>`, `risk:<class>` | `Gate<ToolPolicySubject>(id, gate)` | `Gate` | Carries the declared approval policy of a tool. No edge leads a message to it (section 4.5) |

One message type travels every edge, and its kind chooses the edge:

```csharp
public sealed record TurnSignal(TurnSignalKind Kind, RunCursor Cursor, IReadOnlyList<string> ApprovalIds, string? InputRequestId);
public enum TurnSignalKind { Advance, Decisions, Input, Decided, Answered, Finished }
```

| From | To | Taken when |
|---|---|---|
| `start` | `turn` | always |
| `turn` | `turn` | `Advance`: the step is committed and another follows |
| `turn` | `decisions` | `Decisions`: the step waits for approvals |
| `decisions` | `turn` | always; the answer is a signal of kind `Decided` |
| `turn` | `input` | `Input`: the step waits for the user |
| `input` | `turn` | always; the answer is a signal of kind `Answered` |
| `turn` | `finish` | `Finished` |

The loop is a cycle in the graph. Agent Framework runs a graph in supersteps and Prism AI Workflow records a checkpoint as each superstep commits, so every step of the agent ends at a checkpoint (STA-1). A loop run inside one node would get one checkpoint for the whole node, which is why the turn is not written that way.

The graph is the same on every build of a version, because it is a function of the version's tool list. Prism AI Workflow rebuilds the definition on every claim and resumes its checkpoint into it, so a graph that changed between builds would not match its own checkpoint. The configuration hash of an agent version covers its tools ([04](04-agent-runtime.md), section 2), which makes the graph as stable as the version.

**What the turn does with an outcome.**

| `StepOutcome` | The turn executor |
|---|---|
| `Continue(next)` | Returns `Advance` with the next cursor. If `IRunSegment.StopRequested` is set, it does so only after section 3.8's wait |
| `Wait` with approvals | Raises each approval (section 4.2), then returns `Decisions` with their ids |
| `Wait` with a question | Returns `Input` with the request id |
| `Suspend` | Calls `IInstanceControl.SuspendAsync` for its own instance, as its last act. Prism AI Workflow suspends by cancelling the run in flight, so the executor is cancelled as it returns; the step is committed by then, and nothing is lost (*read, not run*: no test of that repository has a node suspend its own instance). The instance becomes `Suspended`. `IInstanceControl.ResumeSuspendedAsync` makes it claimable again, and the same step is advanced |
| `Finished`, completed | Returns `Finished`; the outcome becomes the instance's result |
| `Finished`, failed | Throws `WorkflowDeadStopException(message, code)`. The engine has already committed the run's end, so the exception only tells Prism AI Workflow that the instance is over and that a retry cannot help |
| `Finished`, cancelled | Lets the cancellation propagate; the instance is already `Cancelled` |

**No gate on the graph's own nodes.** Prism AI Workflow lets a tenant put a gate on any node that is bound with `Node`. A gate on `turn`, `start` or `finish` would break the run: a loop passes on the first decision of a gate, and a rejection ends the instance (section 4.2). The host package therefore decorates `IGateConfigurationService`, and refuses a policy for any node of an agent workflow that is not a `tool:` or `risk:` subject (finding N16).

### 3.4 Checkpoints and the cursor

| Aspect | Design |
|---|---|
| What a checkpoint holds | The pending `TurnSignal`, which holds the cursor. No executor keeps state of its own |
| Where it is stored | Agent Framework's `ICheckpointStore<JsonElement>`, which Prism AI Workflow implements over its stores, under the instance id as session id. `WorkflowInstance.LatestCheckpointId` points at the newest |
| Format version | `RunCursor.FormatVersion`, and a `format_version` column on every journal row. A release reads what any earlier release of the same major version wrote (STA-5) |
| Reconciliation | The journal is the authority for progress. On each advance the stepper compares the cursor with it: a cursor one step behind means the process stopped after the commit and before the checkpoint, and the stepper returns `Continue` at once. A cursor ahead of the journal cannot happen in a healthy store |
| Rejection | A cursor of an unknown format version, or one ahead of the journal, is refused with `checkpoint.unsupported` or `checkpoint.corrupt`. The run ends failed with that reason, an event and a log record say so, and the run is never resumed from that checkpoint (STA-9). A release writes only formats that the previous minor release can read ([11](11-observability-hosting-and-operations.md), section 12), so an unknown format version is not something a rolling upgrade produces |
| Integrity in the store | The PostgreSQL checkpoint store keeps a SHA-256 of each payload and verifies it on read. That is a requirement on the store package of FLW-1 (section 5) |

### 3.5 Status

Prism AI Workflow's record is the authority for the status of a run (AGT-12, STA-12).

| `InstanceStatus` | Condition | Run status |
|---|---|---|
| `Pending`, `Dispatchable` | | pending |
| `RetryScheduled` | | pending, with `NextRetryAt` shown as the time of the next attempt |
| `Running` | | running |
| `AwaitingApproval` | | waiting for approval |
| `AwaitingInput` | a pending request on the port `decisions` | waiting for approval |
| `AwaitingInput` | a pending request on the port `input` | waiting for input |
| `Suspended` | | suspended |
| `Completed` | | completed |
| `DeadStopped` | the run record holds an end reason | failed, with that reason |
| `DeadStopped` | terminal reason `WorkflowVersionUnavailable` | failed, `agent.version_unavailable` |
| `DeadStopped` | terminal reason `ApprovalExpired` | failed, `approval.expired` |
| `Failed` | host retries exhausted, or a retryable failure after the instance's maximum lifetime (finding N15) | failed, `host.retries_exhausted` |
| `Cancelled` | | cancelled |

`AwaitingInput` also means an escalated failure in Prism AI Workflow. `AgentRunWorkflow.Classify` never returns `Escalate`, so a run never reaches that meaning.

`GetStateAsync` reads the instance, its requests and its approvals, and applies this table. A single run is therefore always read from the authority. Lists of runs are read from the projection in the run record, which follows the authority by the delay of section 3.6.

**Runs without an instance of their own.** A child run, started by a delegation, runs inside its parent's step and has no instance. Its record holds its own status: running while its root's segment advances it, waiting when its step returned `Wait`, and its end when it has ended. The root's instance is the authority for whether anything is running at all, so a child whose root is parked, suspended or cancelled is shown as its root is. A run of an agent node (section 7) is in the same position inside a business workflow's instance.

**Suspending a run.** Prism AI Workflow's own suspend stops a run in flight at once. `IRunHost.SuspendAsync` must let the step in flight finish, so for a running instance the host does not call it: it sets `runs.suspend_requested`, the segment reports `StopRequested`, the stepper returns `Suspend` when the step is committed, and the turn executor then suspends its instance (section 3.3). For a pending or parked instance the host calls `IInstanceControl.SuspendAsync` directly. `IRunHost.ResumeAsync` calls `ResumeSuspendedAsync`. Prism AI Workflow's `ResumeAsync` is another operation, a re-run from a checkpoint, and the host does not use it.

### 3.6 Events, the projection and lifecycle handlers

The turn executor emits a run event in one of three ways.

| Run event | Emitted as | Stored |
|---|---|---|
| `content.delta`, `reasoning.delta` | `INodeNotifier.EmitReservedAsync("llm.delta", …, transient: true)` | No: delivered live only |
| `model.completed` | `INodeNotifier.EmitReservedAsync("llm.completed", …, transient: false)`, with model, tokens, cost, latency and finish reason | Yes. The instance's timeline then shows an agent's model calls like those of any workflow |
| Every other run event | `INodeNotifier.NotifyAsync("<type>", payload)`, which stores it as `custom.<type>` | Yes |

`PrismWorkflowEventMapper` turns stored events back into run events. Each keeps the sequence of the event it came from.

| Prism AI Workflow event | Run event |
|---|---|
| `workflow.started`, first claim | `run.started` |
| `workflow.started` with `resumed: true` | `run.resumed` |
| `custom.<type>` | the run event of that type: `step.started`, `step.completed`, `tool.started`, `tool.completed`, `guardrail.verdict`, `context.supplied`, `handoff`, `delegation.started`, `delegation.completed` |
| `llm.delta`, `llm.completed` | `content.delta` or `reasoning.delta`; `model.completed` |
| `approval.requested`, `approval.decided`, `approval.expired` | `approval.requested`, `approval.decided`, `approval.expired` |
| `request.pending`, `request.answered` on the port `input` | `input.requested`, `input.received` |
| `request.pending`, `request.answered` on the port `decisions` | none; the approval events already say it |
| `workflow.waiting` | `run.suspended`, with the status it waits in |
| `instance.suspended`, `instance.resumed` | `run.suspended`, `run.resumed` |
| `workflow.terminated` with `Completed` | `run.completed` |
| `workflow.terminated` with `DeadStopped` or `Failed` | `run.failed` |
| `instance.cancelled` | `run.cancelled` |
| `superstep.*`, `executor.*`, `workflow.output` | none; they stay in Prism AI Workflow's timeline |

Prism AI Workflow has no single terminal event: a cancelled instance ends with `instance.cancelled`, and one that an approval expiry dead-stops ends with `approval.expired`, neither followed by `workflow.terminated`. `approval.expired` is stored after every expiry, whatever its action, and only the `onExpiry` of its payload says whether the instance was dead-stopped. The mapper treats `workflow.terminated`, `instance.cancelled` and an `approval.expired` of that kind as terminal, and `ReadEventsAsync` also ends when the instance's status is terminal and its last stored event has been read.

**Reading and following.** `ReadEventsAsync` follows the pattern of Prism AI Workflow's own event stream: subscribe to `INotificationBus.SubscribeAsync(instanceId)`, then read `IEventStore.ReadAsync(instanceId, afterSequence)`, then drop what the subscription delivers with a sequence at or below the last one read. Transient events carry the sequence 0 and are passed through as they arrive.

**The projection and the handlers.** `RunProjector` keeps the run record in step with the instance and delivers lifecycle events to the handlers that the host application registered (STA-8).

```csharp
public interface IRunLifecycleHandler
{
    ValueTask HandleAsync(RunLifecycleEvent lifecycleEvent, CancellationToken ct);      // at least once; a repeat carries the same DeliveryId
}
public sealed record RunLifecycleEvent(string DeliveryId, RunLifecycleKind Kind, TenantId Tenant, RunId Run, RunEvent Event);
public enum RunLifecycleKind { Started, Suspended, Resumed, Completed, Failed, Cancelled, ApprovalRequested, ApprovalDecided }
```

1. `RunEventObserver` sees every event that this process stores, and wakes the projector for that run. A sweep covers the events that another process stored: every 5 seconds it takes the runs that are not terminal and whose instance has a higher `MaxSequenceAsync` than the run's `projected_sequence`.
2. The projector reads the events after `projected_sequence`. For each one that is a lifecycle event it calls every `IRunLifecycleHandler`, with the stable identifier `<run id>:<sequence>`.
3. It writes the new status and `projected_sequence` in one transaction, after the handlers have returned.

A process that stops between step 2 and step 3 delivers the same events again. That is the at-least-once delivery the requirement asks for, and the identifier is how a handler ignores a repeat. A run whose step returned `Finished` has had its usage, its output and its end reason written by the engine in the step's own commit; the projector adds only the status and the time.

### 3.7 Failures and retries

A failure is retried at one level only (STA-15).

| Failure | Who handles it | How |
|---|---|---|
| A model call fails | The model gateway, inside the step | Retry and fallback ([05](05-model-gateway.md), section 5). When they are exhausted the run ends failed: the stepper returns `Finished` |
| A tool call fails | The tool pipeline, inside the step | Retry by the tool's policy, then an error result to the model, or the end of the run for a tool marked so ([06](06-tools-and-guardrails.md), section 4) |
| A limit, a guardrail block, an invalid output | The engine | `Finished`, failed, with the reason |
| A store of Prism-Agents cannot be reached | The host | The stepper throws `RunHostRetryableException`. `Classify` returns `Retry`: the instance becomes `RetryScheduled` and is claimed again after Prism AI Workflow's backoff |
| The process stops, or the lease is lost | The host | Another instance claims the run and resumes from `LatestCheckpointId`. This does not count as an attempt |
| An exception nobody expected | The host | `Retry`, until `MaxAttempts`; then the instance is `Failed` and the run is failed with `host.retries_exhausted` |

`AgentRunWorkflow.Classify` returns `DeadStop` for `WorkflowDeadStopException`, and `Retry` for everything else. It never throws, because Prism AI Workflow dead-stops an instance whose classifier throws. A step that the host repeats does not repeat what the step already did: the journal returns the model's recorded response and the recorded tool results ([04](04-agent-runtime.md), section 5).

### 3.8 Leases, resumption and shutdown

| Requirement | Delivered by Prism AI Workflow | What Prism-Agents adds |
|---|---|---|
| STA-2: resume on any instance from the last checkpoint | `IInstanceStore.ClaimAsync` claims a `Running` instance whose lease expired; the runner resumes with `InProcessExecution.ResumeStreamingAsync` from `LatestCheckpointId` | The interrupted superstep runs again. The journal makes that a replay, not a repeat |
| STA-3: a waiting run holds nothing | A parked instance has no lease, no thread and no connection, and waits for as long as it takes | Nothing |
| STA-6: a finite, renewable lease | `LeaseOwner` and `LeaseExpiresAt` on the instance; 60 seconds, renewed every 20 (`WorkflowHost:Lease`). A failed renewal cancels the run on the instance that lost it | Nothing |
| NFR-SCL-2: two instances never advance one run | The claim is atomic in the store, and a renewal that fails stops the loser | The step commit is conditional on the step index, so a loser that is slow to stop cannot commit ([02](02-domain-and-data-design.md), section 6) |
| STA-7: shutdown | `DrainService`, which runs beside the dispatcher, stops claiming and waits `WorkflowHost:Drain:GraceSeconds` for runs in flight. The dispatcher cancels what is still running when it stops. A cancelled run is left `Running` with no lease, which another instance claims at once | See below. A process with the role `Starter` has no dispatcher, and so no drain: the host package registers a shutdown hook of its own there, which gives an interactive run the same grace period before it is cancelled |

**Starting no new step at shutdown.** Prism AI Workflow's drain lets a run in flight go on taking supersteps until the grace period ends. The turn executor therefore watches `IHostApplicationLifetime.ApplicationStopping` itself. When it is signalled, the executor finishes the step in progress, and then waits instead of returning the next signal. Prism AI Workflow cancels the waiting run at the end of the grace period, and the run is left claimable, at a checkpoint that precedes no half-done step. The host sets the grace period to 20 seconds by default, so that a process stops within the 30 seconds that the suite allows. Section 5 asks Prism AI Workflow for a way to yield a run at a superstep boundary, which would remove the wait.

**Cancellation across instances.** `IInstanceControl.CancelAsync` marks the instance and publishes a control signal. With Prism AI Workflow's in-process control channel the signal reaches only the instance that published it; another instance that holds the run learns of the cancellation when its next lease renewal fails, up to 20 seconds later. The PostgreSQL messaging adapter of FLW-3 carries the signal between instances.

### 3.9 Agent versions

`AgentRunWorkflowSource : IWorkflowDefinitionSource` answers `FindAsync(WorkflowLookup)` from the agent catalogue ([04](04-agent-runtime.md), section 2).

| Lookup | Answer |
|---|---|
| A name and a version that the catalogue holds | The definition for that version. Prism AI Workflow keeps it in its registry and asks again only after an eviction |
| A name with no version | The current version. Prism AI Workflow asks the source every time, because only the source knows when "current" moves |
| A version that this build does not hold, and that another instance has reported within `Prism:Agents:RunHost:VersionGrace` (15 minutes) | The source throws, as it does when the catalogue cannot be read, and the claim is rescheduled. An instance that holds the version claims the run. This is what lets two builds share a database during a rolling upgrade (STO-7) |
| A version that no instance has reported within that time | Null. Prism AI Workflow ends the instance with `WorkflowVersionUnavailable`, and the run is failed with `agent.version_unavailable`. It is not resumed under another version (STA-16) |
| The catalogue cannot be read | The source throws, and Prism AI Workflow reschedules the claim as a retry |
| An agent that belongs to one tenant | `ResolvedWorkflow.TenantId` is set, and no other tenant can start or see it |

Each host process reports the versions it holds: it writes them to `agent_versions` at start-up and refreshes `last_seen_at` every five minutes. An instance re-resolves its definition on every claim. A version must therefore answer after a restart, on every instance, for as long as a run started under it can resume. `prism-agents runs versions` lists the versions that still have runs which are not terminal, so that an operator knows which versions a new build must keep ([11](11-observability-hosting-and-operations.md), section 10).

### 3.10 Tenancy

Prism AI Workflow carries the tenant on instances, events, requests, approvals and gate policies, and enforces it nowhere: its control and approval services take an instance id or an approval id and check no tenant. The host package therefore enforces it at both boundaries.

| Boundary | Enforcement |
|---|---|
| `IRunHost` | Every method reads the instance and refuses, as "not found", one whose `TenantId` is not the caller's tenant, before it calls `IInstanceControl` or any store |
| Stores | The PostgreSQL stores apply row-level security under the tenant of the work in progress. The dispatcher's claim and the sweepers act in the system scope. This is FLW-7, and [02](02-domain-and-data-design.md), section 5 states what the tables must carry |
| HTTP, when mapped | The server package's filter ([11](11-observability-hosting-and-operations.md), section 9) |

## 4. Human in the loop

Prism-Agents decides whether a tool call needs approval and what the approver is shown. The run host decides who may approve, how many must agree, and what happens when nobody does. With the Prism AI Workflow host an approval of a tool call is a Prism AI Workflow approval, in the same queue as the approvals of workflow gates (HIL-9).

### 4.1 From policy to an approval request

The author's approval policy is part of the agent definition (HIL-1).

```csharp
namespace Prism.Agents.Tools;

public sealed record ApprovalPolicy(IReadOnlyList<ApprovalRule> Rules);

public sealed record ApprovalRule
{
    public string? Tool { get; init; }                              // a tool name, or null for any tool
    public ToolRisk? Risk { get; init; }                            // a risk class, or null for any class
    public Func<ToolCallView, bool>? When { get; init; }            // over the call's arguments; code only
    public required ApproverRules Approvers { get; init; }
    public bool Locked { get; init; }                               // a tenant may tighten a locked rule, never weaken it
}

public sealed record ApproverRules
{
    public required IReadOnlyList<string> Assignees { get; init; }  // principals or "group:<role>"; never empty
    public int RequiredApprovers { get; init; } = 1;                // quorum
    public TimeSpan? ExpiresAfter { get; init; }                    // null: the deployment's default
    public ApprovalExpiryAction OnExpiry { get; init; } = ApprovalExpiryAction.Reject;
    public IReadOnlyList<string> EscalationAssignees { get; init; } = [];
    public bool AllowEdit { get; init; }                            // the approver may edit the arguments
    public bool SeparateFromRequester { get; init; }                // the approver may not be the user the run acts for
}

public enum ApprovalExpiryAction { Reject, EndRun, Approve }
```

| Rule | Detail |
|---|---|
| First match wins | The deployment's rules are tried first, then the agent's, each in order. A call that no rule matches needs no approval |
| The deployment has rules of its own | `Prism:Agents:Approvals:Rules` holds approval rules for every agent of the deployment, by tool or by risk class. They are always locked. `Prism:Agents:Approvals:LockAuthorRules` locks every author's rule as well (HIL-10) |
| A rule with no approver is an error | Building an agent with such a rule fails, naming the rule ([01](01-solution-structure-and-conventions.md), section 7). Prism AI Workflow lets anyone decide an approval that names no assignee, so the check cannot be left to it |
| Approve on expiry is never a default | `ApprovalExpiryAction.Approve` must be written out, and `Prism:Agents:Approvals:AllowApproveOnExpiry` must be true, which it is not by default (HIL-5) |
| The decision is made once | The verdict for a call is written to the journal with the call. A replayed step reads the verdict; it does not evaluate the policy again |
| A guardrail can ask for approval | A tool-call guardrail that returns `Escalate` produces the same request, under the approver rules of the rule named in the guardrail's configuration ([06](06-tools-and-guardrails.md), section 9) |

What the approver is shown is the request's subject (HIL-6):

```csharp
public sealed record ApprovalRequestSpec
{
    public required string RequestId { get; init; }                 // <run id>/<step>/<call id>: stable across a resume
    public required string Subject { get; init; }                   // tool:<name>, or risk:<class> for a tool bound at run time
    public required TenantId Tenant { get; init; }
    public required AgentRef Agent { get; init; }                   // name and version
    public required RunId Run { get; init; }
    public required string Tool { get; init; }
    public required JsonElement Arguments { get; init; }            // the full arguments, as they will be passed
    public required ToolRisk Risk { get; init; }
    public string? RequestedFor { get; init; }                      // the user the run acts for
    public required DateTimeOffset ExpiresAt { get; init; }
    public required ApproverRules Approvers { get; init; }
    public string? Reason { get; init; }                            // the rule's reason, or a guardrail's
}
```

The request is content: it holds the arguments. It is kept with the call in the journal, encrypted where encryption is on, and is read through `IRunControl.GetApprovalRequestAsync` by a caller who may decide ([04](04-agent-runtime.md), section 11). What a run host stores for an approval is a view without the arguments (section 4.2).

### 4.2 The approval under the Prism AI Workflow host

![Sequence of a tool-call approval: the model asks for a tool call, the response is journalled, an approval is raised, the run parks, an approver decides, the run resumes and executes the call](images/approval-sequence.svg)

*Figure 2. A tool call that needs approval.*

A gate in Prism AI Workflow sits in front of a node, and the agent's tool calls happen inside one node. Reading the code also shows that a gate cannot be reused in a loop: the gate evaluator looks up the latest approval of an instance and an executor id, and nothing consumes an approval, so a gated node that a loop visits again would pass on the earlier decision (*read, not run*). And a rejected gate throws `ApprovalRejectedException`, which the default classifier turns into a dead stop. Running each gated tool call as a gated node, the fallback that the requirements name for FLW-4, therefore does not work on Prism AI Workflow as it stands.

The host does not use a gate. The turn executor raises the approval itself, and the run parks on a request port:

1. For each call that needs approval, the turn executor calls `Runtime.Approvals.RaiseAsync(instanceId, subject, gate, view, superstep, ct)`. The `ApprovalGate` is built from the approver rules. The view is an `ApprovalRequestView`: the request id, the run, the agent and its version, the tool, the risk class, the user the run acts for, the expiry, the reason, and a SHA-256 of the arguments. It does not hold the arguments. Prism AI Workflow stores the view as `ProposedInputJson` and copies it into the payload of `approval.requested`, so whatever is in it reaches the event history and the live stream, and its own approval routes return no input at all. An approver's screen therefore reads the full request from Prism-Agents, by the request id. The approval is now in Prism AI Workflow's approval store, with its assignees, quorum and expiry. `RaiseAsync` creates a new approval every time it is called, and a superstep that is replayed after a failure calls it again; so before it raises, the executor looks among the instance's approvals for one whose view carries the same request id, and adopts it (finding N17). The approval's id is recorded with the call in the journal.
2. The executor returns a `TurnSignal` of kind `Decisions`, which travels to the `decisions` port. The port raises a request, the stream ends, and the runner parks the instance. It finds a pending approval and sets `AwaitingApproval`.
3. An approver decides through Prism AI Workflow's `IApprovalService.ApplyDecisionAsync`, or through its HTTP route where the application maps one. Prism AI Workflow checks the assignee and the quorum, stores the decision, stores `approval.decided`, and makes the instance claimable.
4. The claim resumes the instance from its checkpoint. The request is still unanswered, so the runner parks it again, now as `AwaitingInput`, and stores `workflow.waiting`.
5. `RunEventObserver` sees `workflow.waiting` on the instance that ran step 4. If every approval of the round has left the `Pending` state, it answers the request with `IInstanceControl.RespondAsync`, with a `TurnSignal` of kind `Decided`.
6. The instance resumes. The `decisions` port passes the signal to `turn`, which calls `AdvanceAsync` with the same cursor, and with the decisions read from `IApprovalStore` as the segment's answers.
7. The stepper replays the step from the journal and applies each decision ([04](04-agent-runtime.md), section 5).

| Property | How the shape gives it |
|---|---|
| The approval is a Prism AI Workflow approval (HIL-9) | It is created by Prism AI Workflow's coordinator, stored in its approval store, listed by its queue and decided through its service |
| A rejection does not end the run (HIL-2) | The decision is read as data. No gate is evaluated, so nothing throws. FLW-5 is met by the shape, without a change to Prism AI Workflow |
| A decision made before the run has parked is not lost | Two cases, both *read, not run*. A run that halts with only an approval pending could be finalised as completed if the decision landed before the runner looked for it; the request port prevents that, because an unanswered request always parks the run. And a decision that lands between the runner's look for pending approvals and its write of the park leaves the instance `AwaitingApproval` with nothing pending: that write is unconditional, and it undoes the wake that the decision made. `RespondAsync` wakes an instance only from `AwaitingInput`, so an answer alone does not move it. The sweep below does (finding N13) |
| No process holds the run (STA-3, HIL-3) | The instance is parked in the store. Steps 4 and 5 cost one short claim |
| The answer comes from the instance that needs it | Step 5 runs wherever step 4 ran, which is always a process that has the run host. A decision recorded by another process, such as a separate operator console, still wakes the run |
| No decided round stays parked | A sweep runs every 30 seconds, on one worker. For a round whose approvals are all decided and whose request is still pending, it answers the request. If the instance is then still `AwaitingApproval`, it makes it claimable with the transition that Prism AI Workflow's own approval coordinator makes when it wakes an instance: status `Dispatchable` and the lease cleared, through `IInstanceStore.UpdateAsync`. This covers the race above, a process that stopped between steps 4 and 5, and an audit store that failed inside `ApplyDecisionAsync` (finding N7). It is the one place where the host package writes an instance's status itself |
| Two runners for a moment | A decision or an expiry makes the instance claimable, and clears its lease, even while a runner still holds it: in the moment between the raising of an approval and the park (finding N14). A second runner may then enter the same superstep. The step commit is conditional on the step index, so only one of them records anything, and the first has nothing left to do but park |

The subject of an approval is the policy subject, `tool:<name>`. Prism AI Workflow stores it as the approval's `ExecutorId`, so the queue shows which tool an approval is for, and it is the same identifier under which a tenant configures that tool (section 4.5). The built-in gate evaluator would intercept an approval raised under the raising node's own id; `tool:<name>` is never that id.

**How a decision is applied.**

| Decision in Prism AI Workflow | In the run |
|---|---|
| `Approved` | The call executes, with its recorded arguments |
| `Approved`, by `ApproveWithModification` | The approver's edit went to `IRunControl.ProposeArgumentsAsync` first, which validated it against the tool's schema, stored it with the call in the journal, and returned its SHA-256. `ModifiedInputJson` carries that hash and nothing else, so the edited arguments are not in Prism AI Workflow's stores either. The call executes with the stored edit that the hash names, and the tool result tells the model that an approver changed the arguments. A decision that names no stored edit is taken as a rejection, with that reason |
| `Rejected`, by a person | The call does not execute. The tool result is the rejection and its comment, and the run continues (HIL-2) |
| `Rejected`, by expiry | As a rejection with the reason "the approval expired", unless the rule names escalation approvers (section 4.4) |
| `Cancelled` | The run was cancelled; nothing executes |

If any call of a step waits for approval, no call of that step executes until every decision of the step is in. A model that asks for two calls in one response may mean the second to follow the first.

### 4.3 Who may decide

| Rule (HIL-7) | Delivered by |
|---|---|
| Only a named assignee decides | Prism AI Workflow: the decider must equal an assignee, or hold the role of a `group:<role>` assignee. A decision by anyone else is refused as `Forbidden` |
| The refusal is audited | The host: `SuiteAuditStore` records the refused decision. Prism AI Workflow does not audit a refusal itself; `RunEventObserver` does it from the service's result where the server package made the call, and section 5 asks Prism AI Workflow to do it for every caller |
| The approver is not the requester | The host. Prism AI Workflow has the rule `RequireSegregationOfDuties`, but it never records who started an instance, so the rule refuses nobody (a test of that repository pins this). `RunEventObserver` compares each decider with the run's user. A decision by the requester is not honoured: it is audited as `approval.decision_refused`, and a new approval is raised for the same call |
| A decision made through Prism-Agents | `IRunControl.DecideAsync`, and a framework caller's response where the deployment allows one ([04](04-agent-runtime.md), section 3.1), both call `IRunHost.AnswerAsync` with an approval outcome. Under this host that is a call of `IApprovalService.ApplyDecisionAsync` with the decider's identity, so every rule of this table applies to it as to a decision made in the queue |
| The approver belongs to the tenant | The HTTP boundary. `ApplyDecisionAsync` checks no tenant, so the server package refuses a decision on an approval of another tenant before it calls the service |

### 4.4 Expiry, quorum and escalation

| Requirement | Design |
|---|---|
| Time limit (HIL-5) | `ApprovalGate.Expiry`, from the rule or from `Prism:Agents:Approvals:DefaultExpiry` (24 hours). Prism AI Workflow's expiry sweeper applies it |
| Default on expiry is reject | The host always sets `ApprovalGate.OnExpiry` explicitly, to `Reject`. Prism AI Workflow's own default is `DeadStop`, which the host uses only for `ApprovalExpiryAction.EndRun` |
| A deployment can forbid approval on expiry | `AllowApproveOnExpiry` is false by default. A gate policy that a tenant stored with `autoApprove` is refused when it is read, and the rule's own action stands |
| Quorum (HIL-8) | `ApprovalGate.RequiredApprovers`. Prism AI Workflow counts one vote per decider, approves at the quorum, and rejects at the first rejection |
| Escalation (HIL-8) | The host. Prism AI Workflow's `Escalate` action neither reassigns an approval nor extends its window, so the host never passes it. A test of that repository pins the unchanged window; that the assignees stay is read from the code. When an approval expires and its rule names escalation approvers, the host raises a second approval for the same call, assigned to them, with a window of its own. The round is complete only when that one is decided |

### 4.5 Tenant policy

A tenant can tighten the approval policy of an agent's tools without a redeploy, and cannot weaken what is locked (HIL-10). Prism AI Workflow already has this for gates: a policy per tenant, workflow version and executor, written through `IGateConfigurationService` or its HTTP routes, with a floor that a locked gate keeps.

To use it, each tool has to be an executor that Prism AI Workflow knows. `AgentRunWorkflow` therefore declares one `Gate<ToolPolicySubject>` per tool of the agent version, with the id `tool:<name>`, and one per risk class, with the id `risk:<class>`, for tools that are bound at run time. Each carries the rule that matches it as its declared gate, with `Locked()` where the rule is locked. No edge delivers a message to these nodes. They exist so that the node-configuration interface lists them and accepts a policy for them.

`GatePolicyOverrides : IApprovalPolicyOverrides` resolves the gate that applies to a call:

1. `IGatePolicyStore.FindAsync(tenant, workflowName, version, subject, instanceId)` gives the stored policy: for the instance, else for the tenant, else for the host.
2. `GatePolicyRules.Reconcile(declared, stored)` restores the floor of a locked gate: the mode, the quorum, the edit permission and the separation of duties. Of the expiry action it undoes only a change to automatic approval.
3. The host adds three floors that Prism AI Workflow's reconciliation does not keep: a locked gate keeps its assignees and its expiry action, and an effective gate with no assignee is refused.
4. The result decides. A mode of `RequireApproval` asks for approval whatever the arguments are. A mode of `Autonomous` on a gate that is not locked asks for none. Without a stored policy the author's rule decides, arguments included.

A tenant can therefore tighten any rule, and can relax one only where neither the deployment nor the agent's author locked it (HIL-10). The deployment's own rules are always locked.

A stored policy is read once per run and tool, and cached for 30 seconds per tenant and agent version. A change therefore applies to runs that start after it, and to later steps of a running one.

With the in-process host, `IApprovalPolicyOverrides` is answered from the tenant's settings ([09](09-tenancy-security-and-audit.md), section 2), under the same four rules.

### 4.6 Questions to the user

An agent asks the end user a question with the built-in tool `ask_user` (HIL-4; [06](06-tools-and-guardrails.md), section 10). The call is screened like any other. Instead of executing, it produces a `PendingRequest` of kind `Input`, with the question and an optional JSON Schema for the answer.

| Host | Behaviour |
|---|---|
| Prism AI Workflow | The turn returns `Input`. The `input` port raises a request, and the instance parks as `AwaitingInput`. `IRunControl.AnswerAsync` checks the caller's tenant and the permission `runs.answer`, and validates the answer against the schema. `IRunHost.AnswerAsync` then wraps it in a `TurnSignal` of kind `Answered` and calls `IInstanceControl.RespondAsync`. A second answer is refused as `AlreadyAnswered`. Prism AI Workflow's own request-response route is never offered for an agent's run: it stores what it is given, unvalidated, as the port's response |
| In process | The request is emitted as `input.requested`, and the run waits in memory |

The answer becomes the tool result. A request port in Prism AI Workflow has no expiry; a question with a time limit is ended by the host's own sweep, which answers the request with "no answer was given in time".

### 4.7 Approvals with the in-process host

The request is returned to the caller in the run's event stream, and the run waits in memory (HIL-11).

```csharp
await foreach (RunEvent e in run.Events.WithCancellation(ct))
{
    if (e is ApprovalRequestedEvent request)
        await run.DecideAsync(request.RequestId, ApprovalOutcome.Approve(decidedBy: user.Id), ct);
}
```

```csharp
public sealed record ApprovalOutcome(ApprovalDecision Decision, string DecidedBy, string? Reason, JsonElement? EditedArguments);   // made with Approve, Reject or ApproveWithEdit
public enum ApprovalDecision { Approved, Rejected, Expired, Cancelled }
```

The caller supplies the decision and names who made it. The host enforces what it can know: the decider must be named in the rule's assignees, must differ from the requester where the rule says so, and the quorum must be reached, counting one decision per decider. It cannot know that the caller tells the truth about the decider; the host application authenticated that person, and the audit record states the name the caller gave.

## 5. What Prism AI Workflow must provide

The requirements list eight conditions, FLW-1 to FLW-8. The first table states where each stands after the code was read. The second lists what the reading found beyond them.

| ID | Finding | Design response |
|---|---|---|
| FLW-1 | Confirmed open. There is no PostgreSQL store and no Npgsql reference. The SQL Server package covers nine of the twelve store interfaces: it has no store for audit records, for domain-event subscriptions or for the cache. It creates its schema with `EnsureCreated`, when asked to, and ships no migrations | A package `PrismAI.Workflow.Stores.PostgreSql` in the Prism AI Workflow repository (open question 5), with migrations. [02](02-domain-and-data-design.md), section 5 lists what Prism-Agents needs of it |
| FLW-2 | Confirmed open. The core pins `Microsoft.Agents.AI.Workflows` 1.28.0. Its adapter for framework executors forwards five protected hooks by reflection | Prism AI Workflow moves to 1.29 with the release train. The run graph uses `HostExecutor` and `RawNode` only, so it does not depend on that adapter |
| FLW-3 | Confirmed open. The control channel and the notification bus are in process by default. Only RabbitMQ carries a control signal between instances; the Redis adapter carries live events only, and loses transient ones (*read, not run*) | A package `PrismAI.Workflow.Messaging.PostgreSql`: `IControlChannel` and `INotificationBus` over `LISTEN` and `NOTIFY`. It must carry transient events, or a client connected to one instance sees no deltas from a run that another holds |
| FLW-4 | Narrower than expected. A gate cannot sit inside a node, but an executor can raise an approval with `IApprovalCoordinator.RaiseAsync`, and the approval then has assignees, quorum and expiry. Segregation of duties and escalation do not work | Section 4.2. The host raises approvals itself and compensates for the two rules that do not work (sections 4.3 and 4.4). No change to Prism AI Workflow is on the critical path |
| FLW-5 | Confirmed for gates: a rejection dead-stops the instance. It does not apply to an approval that no gate evaluates | Met by the shape of section 4.2 |
| FLW-6 | Confirmed open. The stores of instances, events, logs, approvals, requests, audit records and checkpoints have no member that deletes; only blobs, gate policies, event subscriptions and cache entries can be removed. The retention service only logs what it would purge | Prism AI Workflow adds erasure to its store interfaces, for an instance and for a tenant. `IRunHost.EraseAsync` and `EraseTenantAsync` call it. Until then, MEM-6 and TEN-8 cannot be met under this host |
| FLW-7 | Confirmed open. The tenant is carried on records and enforced by no store | The store package of FLW-1 applies row-level security. It needs an ambient tenant, because Prism AI Workflow's store members take ids only; the host package sets it around every call |
| FLW-8 | Confirmed open. Limits are per process and per workflow name | Prism-Agents enforces the tenant's limit on concurrent runs at admission ([09](09-tenancy-security-and-audit.md), section 3). No change to Prism AI Workflow is needed |

| # | Found in the code | Consequence | Asked of Prism AI Workflow |
|---|---|---|---|
| N1 | `ApprovalRequest.InitiatorId` is never set, so `RequireSegregationOfDuties` refuses nobody | The host enforces the rule after the decision (section 4.3) | Record the initiator: a parameter of `RaiseAsync`, and of the start request |
| N2 | `ExpiryAction.Escalate` flips a flag; assignees and window stay | The host raises a second approval (section 4.4) | Reassign to the escalation assignees and extend the window |
| N3 | `ApplyDecisionAsync` and `IInstanceControl` check no tenant; an approval with no assignee can be decided by anyone; a refused decision is not audited | Tenant checks at `IRunHost` and at the HTTP boundary; a rule with no approver is refused at build; the host audits a refusal (section 4.3) | A tenant argument on both services, and an audit record for a refused decision |
| N4 | A locked gate does not keep its assignees or its expiry | The host adds the floor (section 4.5) | Include them in `GatePolicyRules.Reconcile` |
| N5 | A writer outside a run takes the next event sequence from a counter of its process, which it first raises to the store's maximum. Two such writers at once, or one beside a runner in flight, can still take the same number. The append then fails on SQL Server's key, and the in-memory store accepts the duplicate (*read, not run*) | The PostgreSQL event store must allocate the sequence in the store | Part of FLW-1 |
| N6 | `IApprovalStore.ClaimExpiredAsync` marks nothing, so two sweepers can process one approval (*read, not run*) | The expiry sweeper runs on the `Worker` role, and the PostgreSQL store claims with a row lock | Part of FLW-1 |
| N7 | In `ApplyDecisionAsync`, the audit write sits between storing the decision and waking the instance. An audit store that throws leaves a decided approval with a parked instance (*read, not run*) | `SuiteAuditStore` never throws: it queues a record it cannot write and retries. The sweep of section 4.2 moves an instance that this leaves parked | Write the audit record after the wake, or make the write best-effort |
| N8 | The drain lets a run take new supersteps until the grace period ends | Section 3.8: the turn waits at the step boundary | A way for a node to yield its run at a superstep boundary |
| N9 | `RetentionService` re-reads the same page of instances with no offset, so it may not end when 100 or more qualify (*read, not run*) | The host leaves that service off | Fix with FLW-6 |
| N10 | These options are bound and never read: `Checkpoint:Cadence`, `Retry:MaxAttempts`, `Approvals:DefaultExpiryHours`, `Approvals:PolicyCacheSeconds`, `Events:*`, `Sse:*`, `Egress:*` | The host sets attempts on the start request and expiry on the gate, and caches policies itself | Read them, or remove them |
| N11 | A request port has no expiry and no authorisation | Section 4.6 | None for version 1.0 |
| N12 | A status of `AwaitingApproval` is reached only while an approval is pending; after the decision the run parks once more as `AwaitingInput` before it resumes | The status mapping of section 3.5 hides it | With N1 to N3 solved, a first-class approval raised from inside a node would remove the request port from the path |
| N13 | The runner writes its park without looking again, and `RespondAsync` wakes an instance only from `AwaitingInput`. A decision that lands between the runner's look for pending approvals and that write leaves the instance `AwaitingApproval` with nothing pending (*read, not run*) | The sweep of section 4.2 makes such an instance claimable | Look again after the park, as the runner already does for a request; let `RespondAsync` wake an instance that waits for approval |
| N14 | A decision or an expiry makes the instance claimable and clears its lease even while a runner holds it | Harmless here: the step commit is conditional, and the first runner is about to park | Make the wake conditional on the instance being parked |
| N15 | A retryable failure after `Retry:MaxLifetimeHours` fails the instance at once. The lifetime is 24 hours from creation, and time spent parked counts | A run that waited two days for an approver and then meets a store that is briefly unreachable is failed. The host's options validation refuses a default approval expiry longer than the lifetime, and the operations guide says to raise the lifetime | Count the lifetime in active time, or let a start request set it |
| N16 | A tenant can configure a gate on every node that is bound with `Node` | A gate on `turn` would break the run. The host refuses such a policy (section 3.3) | Let a definition declare a node that takes no gate |
| N17 | `RaiseAsync` takes no idempotency key, so a superstep that is replayed raises a second approval | The host looks first for an approval with the same request id (section 4.2) | Accept a key |
| N18 | `MapWorkflowApi` maps every route or none. Among them are start, rerun, retry, the event route, diagnostics and subscriptions, which filter by no tenant. The approval routes return no input | The server package allows a list of routes and refuses the rest ([11](11-observability-hosting-and-operations.md), section 9). An approver's view comes from Prism-Agents | Map route groups separately |

None of N1 to N18 is known to block version 1.0. N13 is the one to watch: if the probe shows that the sweep's transition is not safe, tool-call approvals wait for that change in Prism AI Workflow. Each has an interim measure in the host package. Each measure is marked in the code with the item it compensates for, and is removed when Prism AI Workflow closes the item.

## 6. The probe

The requirements ask for a probe that runs an agent with a gated tool on Prism AI Workflow before design starts. This section is its specification. The probe is a test project, `Prism.Agents.PrismWorkflow.Probe`, with a scripted model and Prism AI Workflow's in-memory stores, and then its SQL Server stores for the checks that need two instances.

| # | Question | Passes when |
|---|---|---|
| P1 | Does a cycle `turn` to `turn` produce one checkpoint per step, and does a second instance resume from the latest? | After the process that holds the run is stopped at step 3, another process resumes at step 3, and the model is called for steps 1 and 2 once in total |
| P2 | Can a `HostExecutor` raise an approval under a subject that is not its own id, and does the approval reach the queue with its assignees, quorum and expiry? | `IApprovalStore.QueryPendingAsync` returns it; a decision by a non-assignee is `Forbidden` |
| P3 | Does the run park as `AwaitingApproval` while the approval and the request are both pending? | The instance's status, and one `workflow.waiting` event with the reason `approval` |
| P4 | After the decision, does the run park again on the request, and is `workflow.waiting` stored by the instance that made the claim? | The observer answers within one second without the sweep |
| P5 | Is a decision that lands before the park kept? | With the decision applied between `RaiseAsync` and the end of the superstep, the run resumes and the instance is never `Completed` early. With the decision applied between the runner's look for pending approvals and its park, the run resumes within the sweep's interval. Each repeated 1,000 times |
| P6 | Does a rejection reach the turn as data? | The instance is not `DeadStopped`; the run continues with the rejection as the tool result |
| P7 | Can the same subject be approved again in a later step? | Two calls of one tool in two steps raise two approvals, and the second waits for its own decision |
| P8 | Do several approvals in one step resume the run once, after the last? | Three approvals, decided in any order; the tools execute once each |
| P9 | Is a node declared with `Gate<T>` and no incoming message listed by `IGateConfigurationService.GetNodesAsync`, and is a policy for it accepted and returned by `IGatePolicyStore.FindAsync`? | The tenant's policy changes whether the next call of that tool waits |
| P10 | Does `ApproveWithModification` deliver the modified input to the host unchanged? | The edited arguments reach the tool |
| P11 | Does an expiry with `Reject` wake the run, and with `DeadStop` end it? | The run continues with "the approval expired", or ends failed with `approval.expired` |
| P12 | Does the turn's wait at shutdown leave the run claimable at a step boundary? | After a stop during step 4, another process resumes at step 5, and no step runs twice |
| P13 | Do `llm.delta` and `llm.completed`, emitted by a host executor, reach a live reader and the event store as section 3.6 says? | The delta is delivered and not stored; the completion is stored |
| P14 | Does the run host pass `TCK-RUNHOST`? | The suite of section 8 |
| P15 | Is the sweep's transition safe? | An instance that is `AwaitingApproval` with nothing pending is claimed, finds its answer and continues. The same transition made while a runner holds the instance changes nothing that the step commit does not correct |
| P16 | Does a superstep that is replayed after `RaiseAsync` find the approval it raised? | One approval for each call, after a process is stopped at that point |

If P2, P5, P6 or P15 fails, the shape of section 4.2 does not hold. The fallback is then a change in Prism AI Workflow, items N12 and N13, and the decision record ADR-006 is rewritten. Every other failure has a local remedy.

## 7. An agent as a node of a business workflow

Seam S6 of the suite architecture puts a governed agent into a Prism AI Workflow workflow that someone else wrote. The node type ships in `PrismAI.Agents.PrismWorkflow`, so the dependency still points down.

```csharp
public ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken ct)
{
    ExecutorBinding intake = context.Node(new Intake("intake"));
    AgentNode review = context.AgentNode("review", agent: "claims-reviewer",                // from PrismAI.Agents.PrismWorkflow
        input: (ClaimContext c) => AgentInput.Text($"Review claim {c.ClaimId}."),
        output: (ClaimContext c, RunResult r) => c with { Review = r.Output });
    ExecutorBinding settle = context.Node(new Settle("settle"));

    return ValueTask.FromResult(new WorkflowBuilder(intake)
        .AddEdge(intake, review.Entry).AddEdge(review.Exit, settle)
        .WithOutputFrom(settle).Build());
}
```

`AgentNode` adds the sub-graph of section 3.3 to the workflow, with every node id prefixed by the node's name: `review/turn`, `review/decisions`, `review/input`, and the gate declarations `review/tool:<name>`. The agent therefore runs in a business workflow exactly as it runs alone: one checkpoint per step, approvals in the same queue, the same journal.

| Aspect | Design |
|---|---|
| The run | Each activation of the node is a run of its own. Its run id is derived from the instance id, the node name and the activation's ordinal, so a resumed workflow re-attaches to the run it started |
| The agent version | Fixed when the workflow version is defined. A workflow version names an agent version, because the graph must not change between builds |
| Tenant | The instance's tenant |
| Budget | The agent's own limits. A workflow that runs several agent nodes does not share a budget between them in version 1.0 |
| The run record | `runs.host_ref` holds the instance id and the node name |
| Status | The instance is the business workflow's, so the run has none of its own. Its status is read from the run record and from the requests that are pending under the node's prefix (section 3.5) |

An agent that is bound into a workflow with Agent Framework's own `BindAsExecutor` still works, as any framework agent does (PLT-1). It is then one node: one checkpoint after it, and a tool-call approval surfaces as a framework request with no approver rules. `AgentNode` is the binding to use where either matters.

## 8. Conformance

`TCK-RUNHOST` is an abstract suite in `PrismAI.Agents.Conformance`. A host's test project derives it and supplies a fixture that can start a second instance of the host over the same stores. The suite drives a scripted stepper, so it tests the host and nothing else.

| Group | What it proves |
|---|---|
| Start | The run id is the idempotency key: a second start returns the first and advances nothing. Two concurrent starts with one id produce one run |
| Stepping | `Continue` is followed by another advance with the returned cursor. `Finished` is followed by none. `Suspend` is followed by none until `ResumeAsync`, and then by an advance with the same cursor. A stepper that throws a retryable exception is advanced again with the same cursor; one that returns `Finished` with a failure is not |
| Events | Sequences are gap-free and start at 1. An event is readable before it is delivered. A reader that joins late replays, then follows, on a second instance too. Transient events are delivered and not stored |
| Parking | After `Wait` the run holds nothing and its state lists the requests. `AnswerAsync` resumes it with the answers in `IRunSegment.Answers`. A second answer changes nothing. An answer to a run that is not waiting is refused |
| Cancel and suspend | While running and while parked. A cancelled run advances no further. A suspended run finishes its step and waits |
| Tenancy | A run cannot be read, answered, cancelled, suspended or erased under another tenant |
| Lifecycle | Each lifecycle event reaches a handler at least once, with the same identifier on a repeat |
| Durable hosts only | A run whose instance is stopped resumes on the second instance from its last checkpoint, and the committed steps are not advanced again. Two instances never advance one run at once. A parked run resumes on the second instance. A shutdown leaves every run resumable. `EraseAsync` leaves nothing of the run in the host's stores |

A host declares `Durable` in its descriptor; the suite runs the last group for a host that does, and asserts for one that does not that its descriptor says so.
