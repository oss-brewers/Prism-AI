# 08 — Run Hosting and Human in the Loop

A run host keeps a run alive: it starts the run, records a checkpoint after each step, parks the run while it waits for a person, and resumes it after a failure. Prism-Agents defines the port and ships two hosts (decision D11). It builds no durable run engine: durable runs, and the approvals they wait for, are Prism AI Workflow's.

This document specifies the port, the two hosts, how a tool-call approval and a question to the user park and resume a run, and what Prism AI Workflow must still provide. It satisfies sections 7.7, 7.9 and 7.18 of the requirements.

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

Prism AI Workflow's type and member names were read from its source at commit `1a52965` (package version 1.0.0, not yet released, which is Prism Flowline 1.1.1 under its new name). A statement marked *read, not run* comes from reading a code path that no test of that repository exercises. The probe of section 6 settles each of them before the host is built.

*Revised 2026-12-23 (WP-0.6):* the probe of section 6 ran against `PrismAI.Workflow` 1.0.0 as packed from Prism AI Workflow's working tree on that date, which carries its changes FL-1 to FL-13 except FL-6 ([its change plan](../../design-changes/prism-ai-workflow-changes.md)). Every question the approvals depend on passed, and FL-4 and FL-11 closed eleven of the findings of section 5. The sections marked with this note use what they closed: an approval is raised from inside the turn and the run parks without a request port (section 4.2), the graph's own nodes take no gate, the drain yields at a step boundary, and the compensations for N1 to N4, N8, N12, N13, N16 and N17 are gone. The answers are in [the probe's findings](../../../products/Prism-Agents/tests/Prism.Agents.PrismWorkflow.Probe/ProbeFindings.md).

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

*Revised 2026-12-23 (WP-1.5):* as built, the port's types are in the namespace `Prism.Agents.Hosting` of `Prism.Agents.Abstractions`, beside `RunStartMode`. `StepOutcome` has a fifth case, `Superseded(RunCursor Cursor)`: the segment learnt that another segment committed its step (design 02, section 6), has written nothing and executed nothing since, and the host gives the run up without advancing it. `RunCompletion` carries the terminal status, the end reason, the output and the error; a run that ended without a step to commit (a failed model call, a version that is gone) has its end written by the host's projection (`RunProjection.End`). Until WP-4.6 gives it the approval request, `PendingRequest` carries the step, the call and the tool, and a call's request id is `<run id>/<step>/<call id>`. `IRunSegment.EmitAsync` joins with the events of WP-1.9.

*Revised 2026-12-23 (WP-1.8, WP-1.9):* as built, `IRunHost` and its data types are in `Prism.Agents.Hosting` with the stepper's. `RunHostStartRequest` names the agent and its version as strings (`AgentRef` does not exist). A call on a run the tenant does not have, or that the host does not hold, is refused with `run.not_found`, a code added to the catalogue, and `GetStateAsync` returns null for it. `IRunSegment.EmitAsync` takes an event with the sequence 0; the host gives a stored event the next sequence of the run, stores it, then delivers it. A cancelled run, and one that a host ends because it cannot go on, is ended through the engine's `RunEnder`, which writes the end and emits the last event; for the in-process host this is internal, and a durable host needs a public seam for it (WP-4.1).

*Revised 2026-12-24 (WP-4.1, WP-4.3):* the seam for an end that a host decides is `IRunEndWriter` (`Prism.Agents.Hosting`), implemented by the core over `RunEnder`: it writes the end once, ends the run's unfinished descendants, lets the agent's after-run hooks observe it, and emits the last event through a segment when the host gives one. `IRunLifecycleHandler`, `RunLifecycleEvent` (with `Redelivered`) and `RunLifecycleKind` are in the same namespace; the in-process host tells its handlers as it stores each lifecycle event, and `RunHostRetryableException` is the failure a host retries.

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

*Revised 2026-12-23 (WP-1.8):* as built, `InProcessRunHost` (internal, registered as `IRunHost` with `TryAdd`) declares `OperatorSuspend` and `Erase`. Its settings are `Prism:Agents:RunHost:InProcess`: `EventLogCapacity` (10,000), `FinishedRetention` (5 minutes), `ReaderBufferCapacity` (1,024 events a reader may fall behind before it slows its own run), `MaxAttempts` (3) and `RetryDelay` (1 second, doubling) for an advance that fails as a failure of the host, after which the run ends with `host.retries_exhausted`, and `HostInstance`. A reader that asks for events the log no longer holds is told of the gap by a transient `events.dropped`. Shutdown is `InProcessRunHostLifetime`: on `ApplicationStopping` no new step starts; when the services stop, a run that is not in a step (parked, suspended, waiting to retry) ends at once with `host.lost`, a step in flight may commit until the deadline and is cancelled when it passes, and its run then ends with `host.lost`. Not yet built: the expiry of a request with a time limit (a request has none until WP-4.6 and WP-4.11), and the start-up sweep that marks the runs of a stopped process `host.lost` (it reads across tenants, WP-1.13 and WP-3.6).

The in-process host works with either set of stores. With the PostgreSQL stores a finished run and its journal are durable, but a run in flight when the process stops is not resumed. Its record is marked failed with the reason `host.lost` by the start-up sweep of the next process to use the same database.

## 3. The Prism AI Workflow host

`PrismWorkflowRunHost` is in the package `PrismAI.Agents.PrismWorkflow`, so that the core does not depend on Prism AI Workflow (STA-11, EXT-2). Each run is one Prism AI Workflow instance. Prism AI Workflow then owns the lease, the checkpoints, the wait and the resumption.

*Revised 2026-12-24 (WP-4.1):* as built, the project is `Prism.Agents.PrismWorkflow` and the package `PrismAI.Agents.PrismWorkflow`. Public: `UsePrismWorkflowHost` (on `PrismAgentsBuilder`, with an optional configuration), `PrismWorkflowHostBuilder` (`ConfigureServices`, `ConfigureWorkflow`, `RunBackgroundServices`), `RunHostRole`, `PrismWorkflowRunHostOptions` (`Prism:Agents:RunHost:PrismWorkflow`: `MaxAttempts`, `HostInstance`, `DrainGrace`, `ProjectionSweepInterval`, `VersionReportInterval`; `VersionGrace` from `Prism:Agents:RunHost:VersionGrace`), `IRunCursorUpgrader`, and the graph's data (`AgentRunContext`, `TurnSignal`, `AgentRunOutcome`, `ToolPolicySubject`, `ApprovalRequestView`). The host, the graph, the source, the mapper and the projector are internal. The host declares `Durable`, `ApproverRules`, `OperatorSuspend` and `Erase`; `ApprovalQueue` and `TenantApprovalPolicy` join with WP-4.7 and WP-4.9. A `Worker` runs Prism AI Workflow's dispatcher, drain and approval expiry and the projection's sweep; a `Starter` runs `StarterShutdownHook`; every process projects what it stores and reports the versions it holds.

![The workflow graph of an agent run on Prism AI Workflow: start, a turn node that loops once per step, two request ports on which the run parks, a finish node, and gate declarations per tool](images/run-graph-prism-workflow.svg)

*Figure 1. An agent run as a Prism AI Workflow instance.* *Revised 2026-12-23 (WP-0.6):* the figure still shows the request port `decisions`, which section 4.2 no longer uses: the run parks on the approvals raised by the turn.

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
| 5 | Decorates `INotificationSink` with `RunEventObserver` | The run projection of section 3.6 sees every event the instance stores. *Revised 2026-12-23 (WP-0.6):* it no longer bridges decisions: section 4.2 has no request to answer |
| 6 | Calls `AddBackgroundServices(select)` by role | `Worker`: dispatcher and approval expiry. `Starter`: none, and the shutdown hook of section 3.8. Prism AI Workflow's `Retention` service is left off; section 5 says why |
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
4. Catches the store's unique-key violation, which two concurrent starts with one key can raise because the launcher does not, and reads the instance back with `IInstanceStore.FindByIdempotencyKeyAsync(tenant, runId)`. *Revised 2026-12-23 (WP-0.6):* with the in-memory stores, eight concurrent starts with one key made one instance and each start returned it (probe P14); the catch stays for the PostgreSQL store, which the probe did not run.

A process can stop between the run record and the instance. A sweep finds run records that have been `pending` without a host reference for longer than 30 seconds, and starts them again. Like the other sweeps it runs on one worker at a time, under an advisory lock ([11](11-observability-hosting-and-operations.md), section 11). The start is idempotent, so a second sweep at the same moment would do no harm.

### 3.3 The run graph

`AgentRunWorkflow : IWorkflowDefinition<AgentRunContext, AgentRunOutcome>, INotifyingWorkflow` builds the same graph for every agent version. Only the gate declarations differ.

| Node | Type | Bound with | Role |
|---|---|---|---|
| `start` | `RunStartExecutor : HostExecutor<AgentRunContext, TurnSignal>` | `UngatedNode` | Turns the context into the first signal |
| `turn` | `AgentTurnExecutor : HostExecutor<TurnSignal, TurnSignal>` | `UngatedNode` | Calls `IRunStepper.AdvanceAsync` once and maps the outcome to the next signal; raises the approvals of a step and parks the run on them (section 4.2) |
| `input` | `RequestPort.Create<TurnSignal, TurnSignal>("input")` | `RawNode` | Parks the run until the user answers a question |
| `finish` | `RunFinishExecutor : HostExecutor<TurnSignal, AgentRunOutcome>` | `UngatedNode` | Yields the outcome as the workflow's output |
| `tool:<name>`, `risk:<class>` | `Gate<ToolPolicySubject>(id, gate)` | `Gate` | Carries the declared approval policy of a tool. No edge leads a message to it (section 4.5) |

*Revised 2026-12-23 (WP-0.6):* the port `decisions` is gone, and with it the signal kinds `Decisions` and `Decided`: an approval raised from inside the turn parks the run itself, and the turn is delivered its message again with the outcomes (probe P4, finding N12). The graph's own nodes are bound with `UngatedNode` (P9, N16).

One message type travels every edge, and its kind chooses the edge:

```csharp
public sealed record TurnSignal(TurnSignalKind Kind, RunCursor Cursor, IReadOnlyList<string> ApprovalIds, string? InputRequestId);
public enum TurnSignalKind { Advance, Input, Answered, Finished }   // Revised 2026-12-23 (WP-0.6): Decisions and Decided are gone
```

| From | To | Taken when |
|---|---|---|
| `start` | `turn` | always |
| `turn` | `turn` | `Advance`: the step is committed and another follows |
| `turn` | `input` | `Input`: the step waits for the user |
| `input` | `turn` | always; the answer is a signal of kind `Answered` |
| `turn` | `finish` | `Finished` |

The loop is a cycle in the graph. Agent Framework runs a graph in supersteps and Prism AI Workflow records a checkpoint as each superstep commits, so every step of the agent ends at a checkpoint (STA-1). A loop run inside one node would get one checkpoint for the whole node, which is why the turn is not written that way.

The graph is the same on every build of a version, because it is a function of the version's tool list. Prism AI Workflow rebuilds the definition on every claim and resumes its checkpoint into it, so a graph that changed between builds would not match its own checkpoint. The configuration hash of an agent version covers its tools ([04](04-agent-runtime.md), section 2), which makes the graph as stable as the version.

**What the turn does with an outcome.**

| `StepOutcome` | The turn executor |
|---|---|
| `Continue(next)` | Returns `Advance` with the next cursor. If `IRunSegment.StopRequested` is set, it does so only after section 3.8's wait |
| `Wait` with approvals | Raises each approval and parks the run (section 4.2): it returns nothing, and is delivered the same signal again once every approval is settled. *Revised 2026-12-23 (WP-0.6):* was "returns `Decisions` with their ids" |
| `Wait` with a question | Returns `Input` with the request id |
| `Suspend` | Calls `IInstanceControl.SuspendAsync` for its own instance, as its last act. Prism AI Workflow suspends by cancelling the run in flight, so the executor is cancelled as it returns; the step is committed by then, and nothing is lost (*read, not run* when written; *Revised 2026-12-23 (WP-0.6):* run by the probe, P14, and it holds: the step is committed, no later step is advanced, and after `ResumeSuspendedAsync` the same step is advanced again as a replay). The instance becomes `Suspended`. `IInstanceControl.ResumeSuspendedAsync` makes it claimable again, and the same step is advanced |
| `Finished`, completed | Returns `Finished`; the outcome becomes the instance's result |
| `Finished`, failed | Throws `WorkflowDeadStopException(message, code)`. The engine has already committed the run's end, so the exception only tells Prism AI Workflow that the instance is over and that a retry cannot help |
| `Finished`, cancelled | Lets the cancellation propagate; the instance is already `Cancelled` |

**No gate on the graph's own nodes.** Prism AI Workflow lets a tenant put a gate on any node that is bound with `Node`. A gate on `turn`, `start` or `finish` would break the run: a loop passes on the first decision of a gate, and a rejection ends the instance (section 4.2). *Revised 2026-12-23 (WP-0.6):* the three are bound with `UngatedNode`: Prism AI Workflow refuses a tenant's policy for such a node when it is written, ignores one at run time, and lists the node as not configurable (probe P9). The decorator of `IGateConfigurationService` that this paragraph used to describe is gone (finding N16 is closed).

### 3.4 Checkpoints and the cursor

| Aspect | Design |
|---|---|
| What a checkpoint holds | The pending `TurnSignal`, which holds the cursor. No executor keeps state of its own |
| Where it is stored | Agent Framework's `ICheckpointStore<JsonElement>`, which Prism AI Workflow implements over its stores, under the instance id as session id. `WorkflowInstance.LatestCheckpointId` points at the newest |
| Format version | `RunCursor.FormatVersion`, and a `format_version` column on every journal row. A release reads what any earlier release of the same major version wrote (STA-5) |
| Reconciliation | The journal is the authority for progress. On each advance the stepper compares the cursor with it: a cursor one step behind means the process stopped after the commit and before the checkpoint, and the stepper returns `Continue` at once. A cursor ahead of the journal cannot happen in a healthy store |
| Rejection | A cursor of an unknown format version, or one ahead of the journal, is refused with `checkpoint.unsupported` or `checkpoint.corrupt`. The run ends failed with that reason, an event and a log record say so, and the run is never resumed from that checkpoint (STA-9). A release writes only formats that the previous minor release can read ([11](11-observability-hosting-and-operations.md), section 12), so an unknown format version is not something a rolling upgrade produces |
| Integrity in the store | The PostgreSQL checkpoint store keeps a SHA-256 of each payload and verifies it on read. That is a requirement on the store package of FLW-1 (section 5) |

*Revised 2026-12-24 (WP-4.13; STATUS.md, section 4):* the integrity check is the host's, not the store's: `UsePrismWorkflowHost` decorates Prism AI Workflow's checkpoint store so that each checkpoint is written in an envelope with the SHA-256 of its payload and verified when read, whatever the store. A checkpoint that the store cannot decode, that is not a checkpoint, or that fails its hash is reported, and the previous checkpoint of the instance is read in its place: it is behind the journal, which replays the steps committed since as committed. When the previous one cannot be read either, the instance is dead-stopped with `checkpoint.corrupt`, and the run ends `HostFailed` with that error; it is never retried. A checkpoint without the envelope is read as it is.

### 3.5 Status

Prism AI Workflow's record is the authority for the status of a run (AGT-12, STA-12).

| `InstanceStatus` | Condition | Run status |
|---|---|---|
| `Pending`, `Dispatchable` | | pending |
| `RetryScheduled` | | pending, with `NextRetryAt` shown as the time of the next attempt |
| `Running` | | running |
| `AwaitingApproval` | | waiting for approval |
| `AwaitingInput` | a pending request on the port `input` | waiting for input |
| `Suspended` | | suspended |
| `Completed` | | completed |
| `DeadStopped` | the run record holds an end reason | failed, with that reason |
| `DeadStopped` | terminal reason `WorkflowVersionUnavailable` | failed, `agent.version_unavailable` |
| `DeadStopped` | terminal reason `ApprovalExpired` | failed, `approval.expired`. *Revised 2026-12-23 (WP-0.6):* not reached: an approval raised from inside a node never dead-stops its instance (probe P11). A rule whose expiry ends the run is applied by the turn, and the run record holds the end reason `approval.expired` (section 4.4) |
| `Failed` | host retries exhausted, or a retryable failure after the instance's maximum lifetime (finding N15) | failed, `host.retries_exhausted` |
| `Cancelled` | | cancelled |

*Revised 2026-12-23 (WP-0.6):* the row "`AwaitingInput` with a pending request on the port `decisions`" is gone with the port (section 4.2).

`AwaitingInput` also means an escalated failure in Prism AI Workflow. `AgentRunWorkflow.Classify` never returns `Escalate`, so a run never reaches that meaning.

`GetStateAsync` reads the instance, its requests and its approvals, and applies this table. A single run is therefore always read from the authority. Lists of runs are read from the projection in the run record, which follows the authority by the delay of section 3.6.

**Runs without an instance of their own.** A child run, started by a delegation, runs inside its parent's step and has no instance. Its record holds its own status: running while its root's segment advances it, waiting when its step returned `Wait`, and its end when it has ended. The root's instance is the authority for whether anything is running at all, so a child whose root is parked, suspended or cancelled is shown as its root is. A run of an agent node (section 7) is in the same position inside a business workflow's instance.

**Suspending a run.** Prism AI Workflow's own suspend stops a run in flight at once. `IRunHost.SuspendAsync` must let the step in flight finish, so for a running instance the host does not call it: it sets `runs.suspend_requested`, the segment reports `StopRequested`, the stepper returns `Suspend` when the step is committed, and the turn executor then suspends its instance (section 3.3). For a pending or parked instance the host calls `IInstanceControl.SuspendAsync` directly. `IRunHost.ResumeAsync` calls `ResumeSuspendedAsync`. Prism AI Workflow's `ResumeAsync` is another operation, a re-run from a checkpoint, and the host does not use it.

*Revised 2026-12-24 (WP-4.1, WP-4.2):* there is no column `runs.suspend_requested`: a suspension of a run in a step on the process that is asked is held by that process and reported by the segment, and the turn takes it at the next step boundary, where it suspends its own instance before it advances another step; a run parked, claimable or held by another process is suspended by Prism AI Workflow at once (one in a step elsewhere resumes from its last checkpoint, which its journal makes a replay). `GetStateAsync` applies the table; the projection keeps a started run's record at its last status while its instance is claimable between two claims.

### 3.6 Events, the projection and lifecycle handlers

The turn executor emits a run event in one of three ways.

| Run event | Emitted as | Stored |
|---|---|---|
| `content.delta`, `reasoning.delta` | `INodeNotifier.EmitReservedAsync("llm.delta", …, transient: true)` | No: delivered live only |
| `model.completed` | `INodeNotifier.EmitReservedAsync("llm.completed", …, transient: false)`, with model, tokens, cost, latency and finish reason | Yes. The instance's timeline then shows an agent's model calls like those of any workflow |
| Every other run event | `INodeNotifier.NotifyAsync("<type>", payload)`, which stores it as `custom.<type>` | Yes |

`PrismWorkflowEventMapper` turns stored events back into run events. Each keeps the sequence of the event it came from.

*Revised 2026-12-24 (WP-4.1, WP-4.3):* a run event takes its place among the run's events in the instance's stream as its sequence, from 1 and without gaps, which a read from the stream's start gives the same every time; the instance's own sequence has the gaps of its supersteps and executors. The turn emits each event with the event itself in the payload (`custom.<type>`, `llm.completed`, `llm.delta`). `workflow.started` maps to `run.started` once; `workflow.started` with `resumed`, `workflow.waiting`, `workflow.yielded` and `approval.escalated` map to nothing; `instance.suspended` and `instance.resumed` map to `run.suspended` and `run.resumed`; an end is mapped once, the engine's own first. So a run's events are the in-process host's for the same steps. `projected_sequence` holds the instance's sequence, so that a park, which no run event carries, moves the record; a lifecycle event's identifier is its run event's.

| Prism AI Workflow event | Run event |
|---|---|
| `workflow.started`, first claim | `run.started` |
| `workflow.started` with `resumed: true` | `run.resumed` |
| `custom.<type>` | the run event of that type: `step.started`, `step.completed`, `tool.started`, `tool.completed`, `guardrail.verdict`, `context.supplied`, `handoff`, `delegation.started`, `delegation.completed` |
| `llm.delta`, `llm.completed` | `content.delta` or `reasoning.delta`; `model.completed` |
| `approval.requested`, `approval.decided`, `approval.expired` | `approval.requested`, `approval.decided`, `approval.expired` |
| `request.pending`, `request.answered` on the port `input` | `input.requested`, `input.received` |
| `workflow.yielded` | none: the run is claimable at a step boundary and resumes on another process; it is not suspended. *Revised 2026-12-23 (WP-0.6):* added (probe P12) |
| `approval.escalated` | none: the approval's new assignees and expiry are read from the queue. *Revised 2026-12-23 (WP-0.6):* added (probe P11) |
| `workflow.waiting` | `run.suspended`, with the status it waits in. *Revised 2026-12-23 (WP-0.6):* a run that waits for approvals stores one `workflow.waiting`, with the status `AwaitingApproval` (probe P3), not a second one as `AwaitingInput` |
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

*Revised 2026-12-24 (WP-4.4):* a failure is classified once, in the turn: an `AgentException` whose error is not retryable, other than `RunHostRetryableException`, ends the run with that error through `IRunEndWriter` and dead-stops the instance; everything else is retried from the last checkpoint to `MaxAttempts`, after which the projection ends the run with `host.retries_exhausted`. A cursor of a format this release does not read ends the run with `checkpoint.unsupported` the same way; the fall-back to the previous checkpoint is not built.

### 3.8 Leases, resumption and shutdown

| Requirement | Delivered by Prism AI Workflow | What Prism-Agents adds |
|---|---|---|
| STA-2: resume on any instance from the last checkpoint | `IInstanceStore.ClaimAsync` claims a `Running` instance whose lease expired; the runner resumes with `InProcessExecution.ResumeStreamingAsync` from `LatestCheckpointId` | The interrupted superstep runs again. The journal makes that a replay, not a repeat |
| STA-3: a waiting run holds nothing | A parked instance has no lease, no thread and no connection, and waits for as long as it takes | Nothing |
| STA-6: a finite, renewable lease | `LeaseOwner` and `LeaseExpiresAt` on the instance; 60 seconds, renewed every 20 (`WorkflowHost:Lease`). A failed renewal cancels the run on the instance that lost it | Nothing |
| NFR-SCL-2: two instances never advance one run | The claim is atomic in the store, and a renewal that fails stops the loser | The step commit is conditional on the step index, so a loser that is slow to stop cannot commit ([02](02-domain-and-data-design.md), section 6) |
| STA-7: shutdown | `DrainService`, which runs beside the dispatcher, stops claiming, asks every run to yield at its next superstep boundary, and waits `Prism:Workflow:Drain:GraceSeconds` for runs in flight. A run that yields parks `Dispatchable` at the checkpoint it has just committed (`workflow.yielded`). The dispatcher cancels what is still running when it stops. *Revised 2026-12-23 (WP-0.6):* the yield is FL-11; the probe saw a stop during step 4 leave the run claimable after step 4, and another process resume at step 5 with no step run twice (P12) | Nothing where the dispatcher runs. A process with the role `Starter` has no dispatcher, and so no drain: a run it claimed directly goes on under its lease after a stop, and is cancelled mid-step when the process exits (P12). The host package registers a hosted service there that calls `DispatcherService.StopClaiming()` and `RequestYieldAll()` and waits for `RunningCount` to reach zero, within the same grace period (finding N21) |

**Starting no new step at shutdown.** *Revised 2026-12-23 (WP-0.6):* Prism AI Workflow's drain now asks each run to yield at its next superstep boundary (FL-11, finding N8 closed), so the step in progress finishes and no new one starts; the turn executor no longer watches `IHostApplicationLifetime.ApplicationStopping` or waits. The host sets the grace period to 20 seconds by default, so that a process stops within the 30 seconds that the suite allows; a step that outlasts it is cancelled, and its run resumes from the checkpoint before it. When the stepper reports `StopRequested` for an operator's suspension, the turn still suspends its own instance (section 3.5). *As first written, the turn waited at the boundary until the grace period ended, because the drain let a run take new supersteps.*

**Cancellation across instances.** `IInstanceControl.CancelAsync` marks the instance and publishes a control signal. With Prism AI Workflow's in-process control channel the signal reaches only the instance that published it; another instance that holds the run learns of the cancellation when its next lease renewal fails, up to 20 seconds later. The PostgreSQL messaging adapter of FLW-3 carries the signal between instances.

*Revised 2026-12-24 (WP-4.4, `LongParkTests`):* the simulated week moves the wall clock that the whole host reads — Prism-Agents, and Prism AI Workflow's dispatcher, instance store, leases and expiry sweeper, through the `TimeProvider` they share — forward by seven days at once, while timers and the monotonic timestamp stay the system's, so the dispatcher keeps polling in real time. A run parked on an approval holds no lease and no runner before and after the jump, resumes on its decision with none of the week counted as active time, and an approval whose time ran out during the week is expired by the sweeper. A clock that stands still (`FakeTimeProvider`) is not used: the dispatcher's and the sweeper's polls would stop with it.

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

*Revised 2026-12-24 (WP-9.3; STATUS.md, section 4):* the claim rescheduled because this process does not hold the version uses up no attempt of the instance: `UsePrismWorkflowHost` decorates Prism AI Workflow's instance store so that this one reschedule leaves the attempt count as it was (`RollingUpgradeTests`); otherwise the build without the version could end a healthy run with `host.retries_exhausted` during a rolling upgrade. Interim until Prism AI Workflow offers it (`PW-ELSEWHERE`).

Each host process reports the versions it holds: it writes them to `agent_versions` at start-up and refreshes `last_seen_at` every five minutes. An instance re-resolves its definition on every claim. A version must therefore answer after a restart, on every instance, for as long as a run started under it can resume. `prism-agents runs versions` lists the versions that still have runs which are not terminal, so that an operator knows which versions a new build must keep ([11](11-observability-hosting-and-operations.md), section 10).

### 3.10 Tenancy

Prism AI Workflow carries the tenant on instances, events, requests, approvals and gate policies, and enforces it nowhere: its control and approval services take an instance id or an approval id and check no tenant. The host package therefore enforces it at both boundaries.

| Boundary | Enforcement |
|---|---|
| `IRunHost` | Every method reads the instance and refuses, as "not found", one whose `TenantId` is not the caller's tenant, before it calls `IInstanceControl` or any store |
| Stores | The PostgreSQL stores apply row-level security under the tenant of the work in progress. The dispatcher's claim and the sweepers act in the system scope. This is FLW-7, and [02](02-domain-and-data-design.md), section 5 states what the tables must carry |
| HTTP, when mapped | The server package's filter ([11](11-observability-hosting-and-operations.md), section 9) |

*Revised 2026-12-24 (WP-4.12):* on PostgreSQL the host composes Prism AI Workflow's stores and messaging through `ConfigureServices`, as section 3.1 shows, and gives `prism-agents migrate` the migration of `prism_workflow` with `PrismWorkflowHostBuilder.MigrateSchemaWith`, which registers an `ISchemaMigration`. Prism AI Workflow's schema says its tenant in its own pair of settings, `prism_workflow.tenant_id` and `prism_workflow.scope`, and `TCK-TENANCY` runs on it with that pair (design 09, section 4).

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

*Revised 2026-12-24 (WP-4.6):* as built, `ApprovalRule` keeps the shape of WP-1.1 (tools by name, a lowest risk class, the approvers, the expiry) and gains `When` (over `ApprovalCall`, the call as screening sees it), `Origins`, `RequiredApprovers`, `OnExpiry`, `EscalationAssignees`, `AllowEdit`, `SeparateFromRequester`, `Locked` and `Reason`; `ApproverRules` is the request's. First match wins for the approvers, and every other matching rule tightens the quorum, the expiry, the action on expiry, the edit and the separation, so the stricter always wins. Screening writes `ApprovalTerms` with the call (subject, rule, approver rules, expiry, reason; no content), and `ApprovalRequestSpec` is built from them, the call and the run when it is asked for: the agent and its version as strings, with the step, the call, the arguments' SHA-256 and the rule. A caller without `runs.read_content` receives it without the arguments. The types are in `Prism.Agents.Approvals`.

### 4.2 The approval under the Prism AI Workflow host

![Sequence of a tool-call approval: the model asks for a tool call, the response is journalled, an approval is raised, the run parks, an approver decides, the run resumes and executes the call](images/approval-sequence.svg)

*Figure 2. A tool call that needs approval.*

A gate in Prism AI Workflow sits in front of a node, and the agent's tool calls happen inside one node. Reading the code also shows that a gate cannot be reused in a loop: the gate evaluator looks up the latest approval of an instance and an executor id, and nothing consumes an approval, so a gated node that a loop visits again would pass on the earlier decision (*read, not run*). And a rejected gate throws `ApprovalRejectedException`, which the default classifier turns into a dead stop. Running each gated tool call as a gated node, the fallback that the requirements name for FLW-4, therefore does not work on Prism AI Workflow as it stands.

The host does not use a gate. The turn executor raises the approvals itself, and the run parks on them.

*Revised 2026-12-23 (WP-0.6):* this section was first written for Prism AI Workflow at commit `1a52965`, where an approval raised from inside a node did not park the run: the turn sent a signal to a request port `decisions`, the run parked on the request, parked again as `AwaitingInput` after the decision, and an observer answered the request; a sweep covered a decision that landed just before the park. Prism AI Workflow's FL-4 made an approval raised from inside a node first-class, and the probe (P2 to P8, P15, P16) showed every property below on it. The port, the observer's answer and the sweep are gone. The steps are now:

1. For each call of the step that needs approval, the turn executor calls `Runtime.Approvals.RaiseAsync(instanceId, subject, gate, view, superstep, new ApprovalRaiseOptions { IdempotencyKey = requestId, RaisedByNode = true }, ct)`. The `ApprovalGate` is built from the approver rules. The view is an `ApprovalRequestView`: the request id, the run, the agent and its version, the tool, the risk class, the user the run acts for, the expiry, the reason, and a SHA-256 of the arguments. It does not hold the arguments. Prism AI Workflow stores the view as `ProposedInputJson` and copies it into the payload of `approval.requested`, so whatever is in it reaches the event history and the live stream, and its own approval routes return no input at all (probe P2). An approver's screen therefore reads the full request from Prism-Agents, by the request id. The approval is now in Prism AI Workflow's approval store, with its assignees, quorum and expiry, and with the initiator of the instance, which segregation of duties compares with the decider (section 4.3). The request id is the idempotency key: a superstep that is replayed after a failure raises with the same key and gets the approval it raised before (probe P16, finding N17). The approval's id is recorded with the call in the journal.
2. Every approval of the step is raised before the run is asked to halt. If any is pending, the executor calls `IWorkflowContext.RequestHaltAsync()` once and returns nothing. It does not call `HostExecutor.RequestApprovalAsync` once per call: that method asks the run to halt before it returns, and the run can park while the node is still running (probe P8, finding N19).
3. The stream ends, and the runner parks the instance as `AwaitingApproval`, with no lease, and stores one `workflow.waiting` (probe P3). It parks on an approval it halted on even if that approval was decided before it looked, and it looks again after the park (probe P5, finding N13).
4. An approver decides through Prism AI Workflow's `IApprovalService.ApplyDecisionAsync`, with the caller's tenant, or through its HTTP route where the application maps one. Prism AI Workflow checks the tenant, the assignee, the quorum and segregation of duties, stores the decision, and wakes the instance once the last pending approval of the instance is settled: `AwaitingApproval` to `Dispatchable`, and nothing else (finding N14). It then stores `approval.decided` and writes its audit record.
5. The claim resumes the instance from the checkpoint before the superstep in which the turn halted, and the turn is delivered the same signal again. It advances the step; the stepper returns the same `Wait` from the journal; the raises return the settled approvals; `IApprovalCoordinator.GetOutcomeAsync` gives each outcome; and the turn advances the step again with the outcomes as the segment's answers (probe P4).

*Revised 2026-12-24 (WP-4.1):* on the delivery after the wake, the turn first reads the outcomes of the approvals it raised for the cursor's step and, when every one is settled, advances the step once with them as its answers; raising again and reading the outcomes remains for a step whose approvals were settled before it halted.
6. The stepper replays the step from the journal and applies each decision ([04](04-agent-runtime.md), section 5).

| Property | How the shape gives it |
|---|---|
| The approval is a Prism AI Workflow approval (HIL-9) | It is created by Prism AI Workflow's coordinator, stored in its approval store, listed by its queue and decided through its service (probe P2) |
| A rejection does not end the run (HIL-2) | An approval raised with `RaisedByNode` returns its outcome to the node, rejection and expiry included, and never dead-stops the instance. FLW-5 is met (probe P6) |
| A decision made before the run has parked is not lost | The runner parks on an approval it halted on, whatever its state, and looks again after the park; a decision that finds the instance running leaves it to the runner. Probe P5 repeated both windows — a decision between the raise and the end of the superstep, and one between the runner's look and its park — 1,000 times each, and none was lost (findings N13 and N14 closed) |
| No process holds the run (STA-3, HIL-3) | The instance is parked in the store. Step 5 costs one claim |
| The answer comes from the instance that needs it | There is no answer to deliver: the outcome is read by the turn when it is delivered again, on whichever process claims it. A decision recorded by another process, such as a separate operator console, wakes the run. *Note 2026-12-24 (WP-8.11):* Prism-Agents now has such a console, `Prism.Agents.WebUI.Operator` ([11](11-observability-hosting-and-operations.md), section 9.1), which decides through the server package's routes |
| No decided round stays parked | The decision wakes the instance once its last pending approval is settled (probe P8). The sweep that design 08 first had for this is gone; the probe showed its transition safe (P15) and unnecessary (P5) |
| Two runners for a moment | A decision no longer clears the lease of an instance a runner holds (finding N14). Should a second runner enter a superstep anyway, after a lost lease, the step commit is conditional on the step index, and only one of them records anything (probe P15) |

The subject of an approval is the policy subject, `tool:<name>`. Prism AI Workflow stores it as the approval's `ExecutorId`, so the queue shows which tool an approval is for, and it is the same identifier under which a tenant configures that tool (section 4.5). The built-in gate evaluator would intercept an approval raised under the raising node's own id; `tool:<name>` is never that id.

**How a decision is applied.**

| Decision in Prism AI Workflow | In the run |
|---|---|
| `Approved` | The call executes, with its recorded arguments |
| `Approved`, by `ApproveWithModification` | The approver's edit went to `IRunControl.ProposeArgumentsAsync` first, which validated it against the tool's schema, stored it with the call in the journal, and returned its SHA-256. `ModifiedInputJson` carries that hash and nothing else, so the edited arguments are not in Prism AI Workflow's stores either. The call executes with the stored edit that the hash names, and the tool result tells the model that an approver changed the arguments. A decision that names no stored edit is taken as a rejection, with that reason |
| `Rejected`, by a person | The call does not execute. The tool result is the rejection and its comment, and the run continues (HIL-2) |
| `Rejected`, by expiry | As a rejection with the reason "the approval expired", unless the rule names escalation approvers (section 4.4). *Revised 2026-12-23 (WP-0.6):* Prism AI Workflow records no decider for it (finding N20): a rejection without a decider is read as the expiry |
| `Expired` | By the rule (section 4.4): for `ApprovalExpiryAction.EndRun` the call does not execute and the stepper ends the run failed with `approval.expired`; for an escalated approval's second expiry, as a rejection by expiry. *Revised 2026-12-23 (WP-0.6):* added (probe P11) |
| `Cancelled` | The run was cancelled; nothing executes |

If any call of a step waits for approval, no call of that step executes until every decision of the step is in. A model that asks for two calls in one response may mean the second to follow the first.

*Revised 2026-12-24 (WP-4.7):* as built, `ModifiedInputJson` is `{"argumentsSha256":"<hex>"}`, the canonical hash of `ApprovalArguments.Sha256`; the edit is kept with the call by `IStepJournal.RecordProposedArgumentsAsync` (one proposal a call, the latest), proposed by `IRunControl.DecideAsync` or `ProposeArgumentsAsync`, or by the host when it is called directly, and checked against the tool's schema. An approval names every approver of its quorum; an expiry that rejects is recorded as `Expired` by `system:expiry`, as the in-process host records it; principals are given to Prism AI Workflow without a `user:` prefix. The turn audits `approval.requested`. The queue is `IApprovalQueue` (core, with the approver rules) over the host's `IApprovalQueueSource`, and the host declares `ApprovalQueue`. A second decision through `IRunControl` is refused with `run.already_answered` once the first is journalled. The tool result that tells the model an approver changed the arguments is not built.

*Revised 2026-12-24 (feature gaps of WP-4.7 to 4.10; STATUS.md, section 4):* the tool result that tells the model an approver changed the arguments is built, on both hosts: a decision that approves with an edit is marked with the call (`ToolCallView.ArgumentsEditedByApprover`; PostgreSQL migration V0011, `run_tool_calls.arguments_edited_by_approver`, written in T2's transaction beside the decision it belongs to), since `effective_arguments` alone cannot tell an approver's edit from screening's; the call runs with the edit, and the result recorded at T4, which the model reads and a replayed step reads again, is `{"approval": "An approver changed the arguments of this call before it ran. …", "arguments": <the edit>, "result": <the tool's result>}`.

### 4.3 Who may decide

| Rule (HIL-7) | Delivered by |
|---|---|
| Only a named assignee decides | Prism AI Workflow: the decider must equal an assignee, or hold the role of a `group:<role>` assignee. A decision by anyone else is refused as `Forbidden` |
| The refusal is audited | Prism AI Workflow: `ApplyDecisionAsync` writes `approval.refused` for every refused decision, whoever the caller, and `SuiteAuditStore` puts it in the one audit trail. *Revised 2026-12-23 (WP-0.6):* was the host's, from the service's result; Prism AI Workflow now audits a refusal itself (probe P2, finding N3) |
| The approver is not the requester | Prism AI Workflow. The host sets `StartInstanceRequest.InitiatorId` to the user the run acts for, and `RequireSegregationOfDuties` on the gate of a rule that asks for it; Prism AI Workflow copies the initiator onto each approval and refuses that user's decision as `Forbidden` (probe P2). *Revised 2026-12-23 (WP-0.6):* was the host's, after the decision, because the initiator was never recorded (finding N1, now closed) |
| A decision made through Prism-Agents | `IRunControl.DecideAsync`, and a framework caller's response where the deployment allows one ([04](04-agent-runtime.md), section 3.1), both call `IRunHost.AnswerAsync` with an approval outcome. Under this host that is a call of `IApprovalService.ApplyDecisionAsync` with the decider's identity, so every rule of this table applies to it as to a decision made in the queue |
| The approver belongs to the tenant | Prism AI Workflow: `ApplyDecisionAsync` takes the caller's tenant and answers another tenant's approval as `NotFound`, and audits the attempt (probe P2). `IRunHost.AnswerAsync` passes the run's tenant, and the server package still checks the tenant at the HTTP boundary. *Revised 2026-12-23 (WP-0.6):* was the HTTP boundary alone (finding N3, now closed) |

### 4.4 Expiry, quorum and escalation

| Requirement | Design |
|---|---|
| Time limit (HIL-5) | `ApprovalGate.Expiry`, from the rule or from `Prism:Agents:Approvals:DefaultExpiry` (24 hours). Prism AI Workflow's expiry sweeper applies it |
| Default on expiry is reject | The host always sets `ApprovalGate.OnExpiry` explicitly, to `Reject`. Prism AI Workflow's own default is `DeadStop`, which the host uses only for `ApprovalExpiryAction.EndRun`. *Revised 2026-12-23 (WP-0.6):* on an approval raised from inside a node `DeadStop` does not end the instance: the approval ends `Expired` and the turn receives it (probe P11). The stepper then ends the run failed with `approval.expired`, so `EndRun` is applied by the host |
| A deployment can forbid approval on expiry | `AllowApproveOnExpiry` is false by default. A gate policy that a tenant stored with `autoApprove` is refused when it is read, and the rule's own action stands |
| Quorum (HIL-8) | `ApprovalGate.RequiredApprovers`. Prism AI Workflow counts one vote per decider, approves at the quorum, and rejects at the first rejection |
| Checked first by Prism-Agents (*added 2026-12-24 by WP-4.8*) | `IRunControl.DecideAsync` checks the approver rules the journal keeps before the host is called, counting the escalation approvers as admitted, and audits a refusal as `approval.decision_refused`; the host checks again what only it knows. An escalation is audited as `approval.escalated` on both hosts |
| Escalation (HIL-8) | Prism AI Workflow. For a rule that names escalation approvers the host sets `OnExpiry = Escalate`, `EscalationAssignees` and `EscalationWindow`. On its first expiry the approval stays pending, the escalation approvers join its assignees, its window is extended once, and `approval.escalated` is stored (probe P11). Its second expiry ends it `Expired` (*read, not run*), which the turn reads by the rule: a rejection with the reason "the approval expired". *Revised 2026-12-23 (WP-0.6):* was the host's: a second approval for the same call, because `Escalate` neither reassigned nor extended (finding N2, now closed). The escalation approvers join the first ones rather than replace them, which HIL-8 allows |

*Revised 2026-12-24 (feature gaps of WP-4.7 to 4.10):* an escalation is a run event as well as an audit record: `approval.escalated` (`ApprovalEscalatedEvent`: the request, who may now decide — the first approvers and the escalation approvers — and the new expiry). The in-process host emits it when its timer escalates; on this host the event mapper reads it from the `approval.escalated` that Prism AI Workflow stores. It is not a lifecycle kind.

### 4.5 Tenant policy

A tenant can tighten the approval policy of an agent's tools without a redeploy, and cannot weaken what is locked (HIL-10). Prism AI Workflow already has this for gates: a policy per tenant, workflow version and executor, written through `IGateConfigurationService` or its HTTP routes, with a floor that a locked gate keeps.

To use it, each tool has to be an executor that Prism AI Workflow knows. `AgentRunWorkflow` therefore declares one `Gate<ToolPolicySubject>` per tool of the agent version, with the id `tool:<name>`, and one per risk class, with the id `risk:<class>`, for tools that are bound at run time. Each carries the rule that matches it as its declared gate, with `Locked()` where the rule is locked. No edge delivers a message to these nodes. They exist so that the node-configuration interface lists them and accepts a policy for them.

`GatePolicyOverrides : IApprovalPolicyOverrides` resolves the gate that applies to a call:

1. `IGatePolicyStore.FindAsync(tenant, workflowName, version, subject, instanceId)` gives the stored policy: for the instance, else for the tenant, else for the host.
2. `GatePolicyRules.Reconcile(declared, stored)` restores the floor of a locked gate: the mode, the quorum, the edit permission, the separation of duties, the assignees, the expiry and the expiry action (probe P9). *Revised 2026-12-23 (WP-0.6):* the assignees, the expiry and the expiry action joined the floor with Prism AI Workflow's FL-4 (finding N4, now closed).
3. The host adds the one floor that Prism AI Workflow's reconciliation does not keep: an effective gate with no assignee is refused. *Revised 2026-12-23 (WP-0.6):* was three floors; the other two are now Prism AI Workflow's.
4. The result decides. A mode of `RequireApproval` asks for approval whatever the arguments are. A mode of `Autonomous` on a gate that is not locked asks for none. Without a stored policy the author's rule decides, arguments included.

A tenant can therefore tighten any rule, and can relax one only where neither the deployment nor the agent's author locked it (HIL-10). The deployment's own rules are always locked.

A stored policy is read once per run and tool, and cached for 30 seconds per tenant and agent version. A change therefore applies to runs that start after it, and to later steps of a running one.

With the in-process host, `IApprovalPolicyOverrides` is answered from the tenant's settings ([09](09-tenancy-security-and-audit.md), section 2), under the same four rules.

*Revised 2026-12-24 (WP-4.9):* as built, `IApprovalPolicyOverrides` is public (`Prism.Agents.Approvals`); the core answers from the current version of `TenantSettings.Approvals`, written with `ITenantAdministration.UpdateApprovalPolicyAsync` under `policy.write` and audited as `policy.change`. `GatePolicyOverrides` reads the stored gate of each subject, the host's scope then the tenant's, and falls back to the settings for a subject with none; the floor of a locked rule, and the refusal of a request with no approver, are the evaluator's; a stored action on expiry is not read; nothing is cached by the host. A policy that cannot be read makes a call that a rule covers wait under it and denies any other with `policy.unavailable`, audited.

### 4.6 Questions to the user

An agent asks the end user a question with the built-in tool `ask_user` (HIL-4; [06](06-tools-and-guardrails.md), section 10). The call is screened like any other. Instead of executing, it produces a `PendingRequest` of kind `Input`, with the question and an optional JSON Schema for the answer.

| Host | Behaviour |
|---|---|
| Prism AI Workflow | The turn returns `Input`. The `input` port raises a request, and the instance parks as `AwaitingInput`. `IRunControl.AnswerAsync` checks the caller's tenant and the permission `runs.answer`, and validates the answer against the schema. `IRunHost.AnswerAsync` then wraps it in a `TurnSignal` of kind `Answered` and calls `IInstanceControl.RespondAsync`. A second answer is refused as `AlreadyAnswered`. Prism AI Workflow's own request-response route is never offered for an agent's run: it stores what it is given, unvalidated, as the port's response |
| In process | The request is emitted as `input.requested`, and the run waits in memory |

The answer becomes the tool result. A request port in Prism AI Workflow has no expiry; a question with a time limit is ended by the host's own sweep, which answers the request with "no answer was given in time".

*Revised 2026-12-24 (WP-4.10):* as built, a call of `ask_user` is journalled with the verdict `input` and makes the step wait with a `PendingRequest` of kind `Input` that carries the question and the schema; the answer is journalled at T4 as the call's result. `IRunControl.AnswerAsync` admits the run's own user, or a caller with `runs.answer`, checks the answer against the schema, and refuses a second answer with `run.already_answered`. On this host the question travels in the port's `TurnSignal`, so it reaches the input-requested event; the turn parks on one question at a time. `ask_user` has no time limit, so the sweep is not built.

*Revised 2026-12-24 (feature gaps of WP-4.7 to 4.10; STATUS.md, section 4):* a question has a time limit when the deployment sets `Prism:Agents:Approvals:QuestionExpiry` (none by default, so a question waits as before); the limit runs from the response that asked (`StepRecord.Response.RespondedAt`), so every process computes the same moment, which `PendingRequest.ExpiresAt`, `TurnSignal.ExpiresAt` and `input.requested` carry. When it passes, the in-process host's timer, or on this host `QuestionExpirySweep` (every `ProjectionSweepInterval`, in a process with the worker role, over the run graphs' instances that wait for input), answers the question through `IRunHost.AnswerAsync` as `system:expiry` with "No answer was given in time.", which the model reads as the call's result; the audit record of that answer has the system as its actor. A question a person answered first is no longer pending and is left alone.

*Revised 2026-12-24 (WP-4.13; STATUS.md, sections 2 and 4):* a superstep replayed after its process stopped before its checkpoint raises the question again under a new request of Prism AI Workflow, and the earlier request stays pending. An answer goes to the newest pending request, which is the one the instance waits on, and closes the older ones; the run's pending requests list the question once. An answer given between the stop and the replay lands on the earlier request, and the question is asked again (`PW-REQ-REPLAY`).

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

*Revised 2026-12-24 (WP-4.11):* as built, the host enforces the approver rules and declares `ApproverRules` (section 2's table said it does not). A `group:<name>` assignee admits a decider whose groups, passed in `RequestAnswer.DeciderGroups`, hold it; when the caller says nothing of the groups the host takes the decider on the caller's word, and `IRunControl.DecideAsync` always passes the caller's roles. A refusal is `approval.decision_refused`, audited, and changes nothing. Expiry runs on the host's clock: one escalation where the rule names escalation approvers, then the action on expiry, with `system:expiry` as the decider; `EndRun` is applied by the stepper. A rejection's comment is journalled and the model reads it. `UseInlineApprover` registers a callback that decides as the run parks, which the testing package's `ScriptedApprover` uses.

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

### 5.1 After the probe

*Revised 2026-12-23 (WP-0.6):* this subsection is new. The tables above record what the code at `1a52965` showed. Prism AI Workflow's changes FL-1 to FL-13 (except FL-6), in its working tree on 2026-12-23, answered most of what they ask, and the probe of section 6 confirmed what it could reach. The answers and the tests that gave them are in [the probe's findings](../../../products/Prism-Agents/tests/Prism.Agents.PrismWorkflow.Probe/ProbeFindings.md).

| # | State | Probe | Interim measure of this design |
|---|---|---|---|
| N1 | Closed: the initiator is recorded on the start request and on each approval | P2 | Dropped (section 4.3) |
| N2 | Closed: escalation adds the escalation approvers and extends the window once | P11 | Dropped (section 4.4) |
| N3 | Closed: the control and approval services take the caller's tenant; a refusal is audited | P2, P14 | The tenant check in `IRunHost` stays; the host's audit of a refusal is dropped (section 4.3) |
| N4 | Closed: a locked gate keeps its assignees, quorum, expiry and expiry action | P9 | Two of the host's three floors dropped (section 4.5) |
| N5, N6, N9 | Closed in the stores (FL-1, FL-5); not probed | — | The store contracts of `PrismAI.Workflow.Testing` run on PostgreSQL in WP-4.12 |
| N7 | Closed: the wake comes before the audit write, which is retried and never propagated; not probed directly | P5 covers the windows | `SuiteAuditStore` still never throws |
| N8 | Closed: the drain yields each run at a superstep boundary | P12 | The turn's wait dropped (section 3.8) |
| N10, N15, N18 | Options read or removed; lifetime counts active time; route groups. Not probed, except that the approval routes still return no input | P2 | The approver's view still comes from Prism-Agents (section 4.2) |
| N11 | Open: a request port has no expiry | — | The host's sweep for questions with a time limit stays (section 4.6) |
| N12 | Closed: an approval raised from inside a node resumes the node with its outcome | P4 | The port `decisions` and the decision bridge dropped (sections 3.3, 4.2) |
| N13 | Closed: the runner parks on an approval it halted on and looks again after the park | P5, P15 | The sweep dropped (section 4.2) |
| N14 | Closed: a wake moves only a parked instance | P5 | — |
| N16 | Closed: `UngatedNode` | P9 | The decorator of `IGateConfigurationService` dropped (section 3.3) |
| N17 | Closed: `RaiseAsync` takes an idempotency key | P16 | The lookup by view replaced by the key (section 4.2) |
| N19 | New: `RequestApprovalAsync` asks the run to halt before it returns, so the run can park while the node still runs | P8 | The turn raises every approval of a step, then halts once (section 4.2) |
| N20 | New: an approval that expires with `Reject` has no decider and no reason | P11 | A rejection without a decider is read as the expiry (section 4.2) |
| N21 | New: a process without the dispatcher has no drain for the runs it claimed directly | P12 | The `Starter` role's shutdown hook (section 3.8) |

N19 to N21 are proposed to Prism AI Workflow in [the WP-0.6 record](../implementation/records/wp-0.6-prism-ai-workflow-proposals.md). None blocks version 1.0, and none is on the critical path.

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

*Revised 2026-12-23 (WP-0.6):* answered by work package 0.6, in `tests/Prism.Agents.PrismWorkflow.Probe` with Prism AI Workflow's in-memory stores shared by two processes in one test process (not a database in a container: the PostgreSQL run of the questions that need two processes is WP-4.12's and WP-4.13's). P2, P5, P6 and P15 passed, in the shape first written and in the shape section 4.2 now has; N12 and N13 were closed by Prism AI Workflow meanwhile, and ADR-006 is revised to use that. P14 is answered for what the engine decides; `TCK-RUNHOST` itself runs against the host in WP-4.1 and WP-4.13. The answers are in [the probe's findings](../../../products/Prism-Agents/tests/Prism.Agents.PrismWorkflow.Probe/ProbeFindings.md) and its record, `results/1.0.0/summary.txt`.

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

`AgentNode` adds the sub-graph of section 3.3 to the workflow, with every node id prefixed by the node's name: `review/turn`, `review/input`, and the gate declarations `review/tool:<name>`. *Revised 2026-12-23 (WP-0.6):* `review/decisions` is gone with the port (section 4.2). The agent therefore runs in a business workflow exactly as it runs alone: one checkpoint per step, approvals in the same queue, the same journal.

| Aspect | Design |
|---|---|
| The run | Each activation of the node is a run of its own. Its run id is derived from the instance id, the node name and the activation's ordinal, so a resumed workflow re-attaches to the run it started |
| The agent version | Fixed when the workflow version is defined. A workflow version names an agent version, because the graph must not change between builds |
| Tenant | The instance's tenant |
| Budget | The agent's own limits. A workflow that runs several agent nodes does not share a budget between them in version 1.0 |
| The run record | `runs.host_ref` holds the instance id and the node name |
| Status | The instance is the business workflow's, so the run has none of its own. Its status is read from the run record and from the requests that are pending under the node's prefix (section 3.5) |

An agent that is bound into a workflow with Agent Framework's own `BindAsExecutor` still works, as any framework agent does (PLT-1). It is then one node: one checkpoint after it, and a tool-call approval surfaces as a framework request with no approver rules. `AgentNode` is the binding to use where either matters.

*Revised 2026-12-24 (WP-4.14):* as built, an activation of `AgentNode` starts the agent's run as an instance of its own, the run graph of section 3.3, rather than adding the sub-graph to the workflow: the run keeps its own status, host reference, events and erasure, and the run host, `IRunControl` and the projection serve it unchanged. `context.AgentNode<TContext, TOut>(name, agent, input, output, agentVersion)` returns the node, whose parts are the entry `<name>`, the port `<name>/run` and the exit `<name>/result`; `WorkflowBuilder.AddAgentNode(node)` wires the entry to the port and the port to the exit, and the author adds the edges to `Entry` and from `Exit`. The input is the run's user message, as text; the version is the agent's current one when null. The entry numbers the activation in the instance's state and starts the run through `IAgentRunner` in the instance's tenant (`RunRequest.Tenant`, new), for the instance's initiator, with the idempotency key `workflow:<instance>/<node>/<ordinal>` and the run id `wf-` and 32 hexadecimal digits of the key's SHA-256, so that a replayed superstep returns the run it started; the instance then waits on the port, holding no lease. An internal linker answers the port when the run ends: it is asked when the port's request is stored, when the run ends (a lifecycle handler) and by a sweep of the instances that wait, and it cancels the runs of an instance that is cancelled or stopped. The exit reads the run's result and makes the output; a run that did not complete dead-stops the instance with its end reason and code. The run's approvals are in Prism AI Workflow's one approval store beside the workflow's own gates, and their view names the workflow instance and the node (`ApprovalRequestView.WorkflowInstance`, `WorkflowNode`). `runs.host_ref` holds the run's own instance.

*Revised 2026-12-24 (WP-4.12, the cancellation gap):* a process that cancelled or stopped a workflow instance and was lost before its linker cancelled the node's run no longer leaves that run to end by itself. The linker's sweep (every `ProjectionSweepInterval`, in a process that executes runs) also reads the run graphs' instances that are not terminal and whose run an agent node started (their idempotency key, the run id, begins `wf-`), finds the workflow instance in the run's idempotency key, and cancels the run through the run host when that instance has ended or is gone, with the instance's status as the reason; it reads each run's record once while the run lives. The sweep cancels directly rather than through the port's request, since a node stopped before its request was stored has none (`AgentNodeSweepTests`).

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

*Revised 2026-12-23 (WP-1.8):* as built, the suite is `RunHostConformanceTests<TFixture>` in `Prism.Agents.Conformance.Hosting`, over `IRunHostFixture` (it starts the host over the suite's stepper) and `IRunHostUnderTest` (the host, `AdmitAsync` to create a run in its stores, and `StartSecondInstanceAsync`, null for a host that is not durable); the scripted stepper is `ScriptedRunStepper`. The groups start, stepping, events, parking, cancel and suspend, and tenancy pass on the in-process host, and an erased run leaves nothing. The lifecycle group joins with the handlers of WP-4.3, and the durable group, skipped with its reason for a host that is not durable, is written with the Prism AI Workflow host (WP-4.1, WP-4.13).
