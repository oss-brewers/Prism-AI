# Phase 4 — Durable runs and people

**Goal.** The durable host: a run is an instance of Prism AI Workflow, advanced one journalled step per segment, which survives the loss of its process at any write. People take part: a tool call waits for an approver, a question waits for its user, and neither holds a thread, a connection or a lease while it waits.

**Milestone.** M4 — Durable.

**Effort.** 18.5 engineer-weeks in 14 work packages.

**Entry criteria.** Phases 1 to 3 are complete as far as work packages 1.8, 2.2, 3.2 and 3.5. Work package 0.6 has answered questions P1 to P16. `PW-1.29` has arrived. `PW-PG` and `PW-ERASE` are needed by work package 4.12 only: everything else is built against Prism AI Workflow's in-memory stores, and its SQL Server stores where a test needs two instances.

**Exit criteria.**

1. `TCK-RUNHOST` passes on the Prism AI Workflow host with every capability it declares, including the cases marked `Durable`, and still passes on the in-process host.
2. `CrashAtEveryWriteTests` passes: for every write of a run, killing the process after that write and resuming yields the same result as an uninterrupted run, with no tool side effect repeated.
3. A run that waits for an approval holds no lease, thread or connection, proved by `LongParkTests` over a simulated week.
4. A decision is applied exactly once, whoever makes it and however it races with a restart, a second decision or expiry.
5. The approval view that Prism AI Workflow stores holds no argument and no content (`ApprovalViewHoldsNoContentTests`).

| WP | Title | Size | Depends on |
|---|---|---|---|
| 4.1 | The Prism AI Workflow host: embedding and the run graph | L | 1.8, 0.6, PW-1.29 |
| 4.2 | Start, status and the cursor | M | 4.1 |
| 4.3 | Events, the projection and lifecycle handlers | L | 4.2 |
| 4.4 | Leases, shutdown, suspension and failures | M | 4.2 |
| 4.5 | Agent versions on the host | S | 4.1, 1.2 |
| 4.6 | Approval policy and the approval request | M | 2.2 |
| 4.7 | Approvals on Prism AI Workflow | XL | 4.3, 4.6 |
| 4.8 | Who may decide; expiry, quorum and escalation | L | 4.7 |
| 4.9 | A tenant's approval policy | M | 4.7 |
| 4.10 | Questions to the user | S | 4.3, 2.9 |
| 4.11 | Approvals with the in-process host | S | 4.6, 1.8 |
| 4.12 | Tenancy on the host, and the isolation suite on its tables | M | 4.2, 3.5, PW-PG, PW-ERASE |
| 4.13 | Durability tests | L | 4.4, 4.7, 3.2 |
| 4.14 | An agent as a node of a business workflow | M | 4.7 |

---

### WP-4.1 — The Prism AI Workflow host: embedding and the run graph

**Requirements:** STA-1, STA-11, STA-17, FLW-2; design 08 §3.1, §3.3 · **Depends on:** WP-1.8, WP-0.6, PW-1.29 · **Size:** L

**Code** — `src/Prism.Agents.PrismWorkflow` (`Prism.Agents.PrismWorkflow`)

| Type | Responsibility |
|---|---|
| `UsePrismWorkflowHost` | The composition extension. Calls `AddWorkflowHost` inside the host's own process (STA-17), registers with `TryAddSingleton` so that the host's choices win, and takes `ConfigureServices` for what the host wants to set on Prism AI Workflow itself |
| `PrismWorkflowRunHost` | `IRunHost` over Prism AI Workflow's launcher, control and stores. Declares `Durable` and the capabilities its stores give it |
| `AgentRunWorkflowSource` | An `AddWorkflowSource` registration that yields the one run graph, `AgentRunWorkflow`, for each agent version |
| `AgentRunWorkflow` | The graph of design 08 §3.3: a `Node` that runs one segment through `IRunStepper.AdvanceAsync`, a `Gate` for approvals and one for input, and edges driven by a `TurnSignal` (`Advance`, `Decisions`, `Input`, and the terminal kinds). `Classify` maps a `StepOutcome` to the signal. *Revised 2026-12-23 (WP-0.6; STATUS.md, section 4):* `start`, `turn` and `finish` are bound with `UngatedNode`; there is no port `decisions` and no signal `Decisions`: the turn raises the approvals of a step and parks the run on them (design 08 §3.3, §4.2) |
| `AgentRunContext` | The instance context: the `RunCursor` and nothing that is content. Serialised as a `JsonElement` with a `ContextType` |
| `RunHostRole` | `Starter`, `Worker` or both, so that a deployment can start runs in one process and execute them in another. *Revised 2026-12-23 (WP-0.6; STATUS.md, section 4):* the `Starter` role registers the shutdown hook of design 08 §3.8 (`DispatcherService.RequestYieldAll`, finding N21) |
| `SuiteAuditStore`, `RunEventObserver` | Adapters that route Prism AI Workflow's audit and notifications into the one audit trail and into the run's events. *Revised 2026-12-23 (WP-0.6; STATUS.md, section 4):* the observer no longer answers a request after a decision |

**Tests** — `tests/Prism.Agents.PrismWorkflow.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `EmbeddedHostTests` | Component | the host starts inside a generic host with one call · no second process or port is needed · the host's own registrations of Prism AI Workflow services are kept · the roles `Starter` and `Worker` each register what they need and no more |
| `RunGraphTests` | Component | each `StepOutcome` maps to its `TurnSignal` · `Continue` loops through the node · `Finished` completes the instance · the context holds a cursor and no content |
| `TCK-RUNHOST` on `PrismWorkflowRunHost` | Conformance | the suite of WP-1.8 with the in-memory stores of Prism AI Workflow; the durable cases run in WP-4.13 on persistent stores |
| `FrameworkProbeTests` at the shared version | Unit | the probe passes at the Agent Framework version that Prism AI Workflow and Prism-Agents both pin (FLW-2) |

**Coverage:** adapter thresholds · **Verify:** `test-component`, `test-conformance`, `probe`

**Done when:** a run started through `IAgentRunner` executes as an instance of Prism AI Workflow with one configuration line; the core still has no reference to a workflow package.

*Revised 2026-12-24 (WP-4.1; STATUS.md, section 4):* the engine's end of a run for a host is `IRunEndWriter`; the host, the graph and the source are internal, and the composition's types public. `TCK-RUNHOST` gains its durable group (a run resumed on a second instance after the first stops; a parked run resumed through a second instance) and its lifecycle case, which pass on this host on Prism AI Workflow's in-memory stores, and skip or pass on the in-process host. A run's event sequence is its place among the run's events. `FrameworkProbeTests` is WP-0.5's probe, unchanged at the version both pin.

---

### WP-4.2 — Start, status and the cursor

**Requirements:** STA-12, AGT-12, STA-5, STA-9; design 08 §3.2, §3.4, §3.5 · **Depends on:** WP-4.1 · **Size:** M

**Code** — `src/Prism.Agents.PrismWorkflow`

| Type | Responsibility |
|---|---|
| Start mapping | `IInstanceLauncher.StartAsync` with `StartInstanceRequest.CorrelationId` as the run identifier, the context of WP-4.1 and `MaxAttempts` from `Prism:Agents:RunHost:PrismWorkflow:MaxAttempts`. Each launcher result (`Accepted`, `Duplicate`, `UnknownWorkflow`, `InvalidContext`) maps to a `RunHostStart` or an error |
| `RunStatusMapper` | The table of design 08 §3.5: every `InstanceStatus`, with its sub-states (`RetryScheduled`, `NextRetryAt`, the dead-stop reasons `WorkflowVersionUnavailable` and `ApprovalExpired`), to the status a caller sees and to a `RunEndReason` |
| Checkpoint and cursor | The cursor is read from `WorkflowInstance.LatestCheckpointId` through `ICheckpointStore<JsonElement>`. `RunCursor.FormatVersion` is checked: an older format is upgraded by a registered upgrader, a newer one is refused |
| `CorruptCheckpointHandler` | A checkpoint that cannot be read ends the run with `HostFailed` and a precise error, after trying the previous checkpoint where the journal shows it is still consistent |

**Tests** — `tests/Prism.Agents.PrismWorkflow.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `RunStatusMappingTests` | Unit | one case for each row of the status table · an unknown instance status maps to a safe value and is logged |
| `RunStatusTests` | Component | the statuses of WP-1.8, now on this host |
| `IdempotentStartTests` | Component | a duplicate correlation identifier returns the first run (adds to WP-1.6) |
| `FormatVersionTests` | Unit | a cursor of the previous format is upgraded · a cursor of a newer format is refused with the versions named · the format version is in every checkpoint |
| `CorruptCheckpointTests` | Integration | a truncated checkpoint, one of the wrong type and one that fails its integrity check each end the run cleanly, or fall back as the design says · none loops |

**Coverage:** adapter thresholds · **Verify:** `test-unit`, `test-component`, `test-integration`

**Done when:** a caller sees one status model on both hosts; a checkpoint written by this version is readable by the next, proved by a committed sample that `FormatVersionTests` reads.

*Revised 2026-12-24 (WP-4.2; STATUS.md, section 4):* the upgrader is `IRunCursorUpgrader`, registered once a format. `CorruptCheckpointHandler` and `CorruptCheckpointTests` are not built: a checkpoint that cannot be read is retried to `MaxAttempts` and ends the run with `host.retries_exhausted`.

*Revised 2026-12-24 (WP-4.13; STATUS.md, section 4):* `CorruptCheckpointHandler` is built in WP-4.13: an envelope with the payload's SHA-256 on every checkpoint, the previous checkpoint read in place of one that cannot be read, and otherwise a dead stop with `checkpoint.corrupt` that ends the run `HostFailed`. `CorruptCheckpointTests` are in `tests/Prism.Agents.PrismWorkflow.Tests` (component) and, on PostgreSQL, in `tests/Prism.Agents.DurabilityTests` (`CorruptCheckpointOnPostgreSqlTests`).

---

### WP-4.3 — Events, the projection and lifecycle handlers

**Requirements:** STA-8, AGT-5; design 08 §3.6 · **Depends on:** WP-4.2 · **Size:** L

**Code** — `src/Prism.Agents.PrismWorkflow`, `src/Prism.Agents.Abstractions` (`Prism.Agents.Hosting`)

| Type | Responsibility |
|---|---|
| `PrismWorkflowEventMapper` | Maps the instance's events and the events that the stepper adds from inside the node to `RunHostEvent`, with sequence numbers that stay ordered across segments |
| `RunProjector` | Keeps the run record in step with the host: reads events after `projected_sequence`, updates status, counters and the end reason, and advances the sequence in the same transaction. Idempotent, and safe to run from two instances |
| `IRunLifecycleHandler`, `RunLifecycleEvent`, `RunLifecycleKind` | The extension point of STA-8: a host's code is told when a run starts, waits, resumes and ends. Delivered at least once, in order for a run, from the projector |
| `ReadEventsAsync` | Reads durable events from a sequence number, so that a caller who reconnects misses nothing. Transient deltas are served live only |

**Tests** — `tests/Prism.Agents.PrismWorkflow.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `RunEventSequenceTests` | Component | the event snapshots of WP-1.9 hold on this host · sequence numbers stay ordered across a resume |
| `RunProjectionTests` | Integration | the run record reaches the host's state · the projector run twice changes nothing · two projectors do not double-count · a projector that stops resumes from `projected_sequence` |
| `LifecycleHandlerTests` | Component | each kind is delivered once in order in the normal case · a handler that throws is retried and does not stop the run · after a crash a kind may be delivered again and is marked as redelivered |
| `TCK-RUNHOST` (events) | Conformance | reading from a sequence number after a restart returns the same events |

**Coverage:** adapter thresholds · **Verify:** `test-component`, `test-integration`, `test-conformance`

**Done when:** a caller who disconnects and reads again from its last sequence number sees every durable event once; the run record is never ahead of the host.

*Revised 2026-12-24 (WP-4.3; STATUS.md, section 4):* `projected_sequence` holds the instance's sequence on this host; the in-process host tells its lifecycle handlers too; a repeat that a projector knows of is marked `Redelivered`.

---

### WP-4.4 — Leases, shutdown, suspension and failures

**Requirements:** STA-2, STA-3, STA-6, STA-7, STA-15, NFR-SCL-1, NFR-SCL-2; design 08 §3.7, §3.8 · **Depends on:** WP-4.2 · **Size:** M

**Code** — `src/Prism.Agents.PrismWorkflow`

| Type | Responsibility |
|---|---|
| Lease use | A segment runs under the lease that `IInstanceStore.ClaimAsync` gave (`LeaseOwner`, `LeaseExpiresAt`). The step commit of the journal is the fence: a holder whose lease was taken over observes `Superseded` and stops (NFR-SCL-2) |
| `DrainService` | On shutdown: asks running segments to stop at the step boundary through `IRunSegment.StopRequested`, waits for the configured drain time, and leaves what remains to be claimed by another instance (STA-7). *Revised 2026-12-23 (WP-0.6; STATUS.md, section 4):* Prism AI Workflow's own drain now yields every run at a superstep boundary (FL-11, probe P12), so where the dispatcher runs the host adds nothing; the host's hook is for the `Starter` role only (WP-4.1) |
| Suspension | `IRunHost.SuspendAsync` and `ResumeAsync` over `IInstanceControl.SuspendAsync` and `ResumeSuspendedAsync`; a suspended run keeps its cursor and holds nothing |
| `RunHostRetryableException`, failure classification | A step's failure is classified once: retryable failures are thrown as retryable so that the host retries the segment from the last checkpoint, up to `MaxAttempts`; the others end the run. No second retry level exists inside the step (ADR-014, STA-15). A dead stop is mapped to an end reason |
| Parking | A run that waits ends its segment. Nothing is held while it waits: no lease, thread, connection or timer in memory (STA-3) |

**Tests** — `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.DurabilityTests`

| Test class | Tier | Cases |
|---|---|---|
| `LeaseExpiryTests` | Durability | a holder that stalls past its lease is superseded · its late commit is refused · the new holder continues from the journal · no tool runs twice |
| `ShutdownTests` | Durability | a graceful stop lets the step commit and parks the run · a stop past the drain time leaves the run claimable · a restarted process resumes it |
| `TwoInstanceTests` | Integration | two processes on one database share runs · each run executes on one at a time · stopping one moves its runs to the other · throughput rises with the second instance (NFR-SCL-1) |
| `RetryLevelTests` | Integration | a retryable failure is retried by the host and not by the step · attempts stop at the maximum and the run ends with the failure (adds to WP-2.3) |
| `LongParkTests` | Durability | a waiting run holds no lease, thread or connection · with the clock advanced by a week it resumes on its answer |
| `SuspendResumeTests` | Integration | suspend at a step boundary · resume continues · cancel while suspended ends the run |

**Coverage:** adapter thresholds · **Verify:** `test-integration`, `test-durability`

**Done when:** exit criterion 3 holds; two instances can be started and stopped in any order during a run without changing its result.

*Revised 2026-12-24 (WP-4.4; STATUS.md, section 4):* the tests of this work package run in `tests/Prism.Agents.PrismWorkflow.Tests`, on shared in-memory stores, in the component tier; `LongParkTests` does not simulate the week, and throughput with a second instance is not measured. The operator's suspension of a run in a step is held by the process that holds it.

*Revised 2026-12-24 (the feature-gap pass; STATUS.md, section 4):* `LongParkTests` now simulates the week, in `tests/Prism.Agents.PrismWorkflow.Tests`: the wall clock of the whole host (Prism-Agents and Prism AI Workflow, which share the host's `TimeProvider`) jumps seven days while timers keep real time, so the dispatcher and the expiry sweeper keep running; the parked run holds no lease and no runner before and after, resumes on its decision without counting the week as active time, and an approval that ran out during the week is expired by the sweeper. Throughput with a second instance is still not measured.

---

### WP-4.5 — Agent versions on the host

**Requirements:** STA-16; design 08 §3.9 · **Depends on:** WP-4.1, WP-1.2 · **Size:** S

**Code** — `src/Prism.Agents.PrismWorkflow`

| Type | Responsibility |
|---|---|
| Version resolution | An instance is bound to the agent version it started with. The workflow source resolves that version's graph, for the instance's tenant (`ResolvedWorkflow.TenantId`) |
| `Prism:Agents:RunHost:VersionGrace` | How long a version that is no longer registered stays resolvable for runs in flight, from `agent_versions.last_seen_at` |
| Version gone | Past the grace period, Prism AI Workflow dead-stops the instance with `WorkflowVersionUnavailable`, which maps to `RunEndReason.AgentVersionUnavailable` |

**Tests** — `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `AgentVersionGoneTests` | Integration | a run resumes on its own version after a deployment that added a newer one · within the grace period an unregistered version still resumes · past it the run ends with `AgentVersionUnavailable` (adds to WP-1.2) |
| `AgentVersionHashTests` | Integration | the version recorded with the instance is the definition's hash (adds to WP-1.2) |

**Coverage:** adapter thresholds · **Verify:** `test-integration`

**Done when:** a rolling deployment that changes an agent does not change the behaviour of runs in flight.

*Revised 2026-12-24 (WP-4.5):* processes report their versions every `Prism:Agents:RunHost:PrismWorkflow:VersionReportInterval` (`AgentVersionReporter`); the cases are `AgentVersionTests` in `tests/Prism.Agents.PrismWorkflow.Tests`.

---

### WP-4.6 — Approval policy and the approval request

**Requirements:** HIL-1, HIL-6, HIL-10; design 08 §4.1 · **Depends on:** WP-2.2 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Approvals`), `src/Prism.Agents`

| Type | Responsibility |
|---|---|
| `ApprovalPolicy`, `ApprovalRule` | When a tool call needs approval: by tool, by risk, by a predicate on the arguments, by origin. Rules of a definition, of the deployment (`Prism:Agents:Approvals:Rules`) and of a tenant combine so that a stricter rule always wins; `Prism:Agents:Approvals:LockAuthorRules` stops a tenant from relaxing an author's rule |
| `ApprovalPolicyEvaluator` | The screening stage that WP-2.2 left as a seam: returns `NeedsApproval` with the rule that asked |
| `ApprovalRequestSpec` | What an approver is shown: the tool, its risk, the proposed arguments, the reason, the run and step, who asked, the expiry and what happens then (`ApprovalExpiryAction`), who may decide. Built from the journal, so that it is the same after a restart |
| `IRunControl.GetApprovalRequestAsync` | Returns the spec to a caller with the permission. Arguments are read from the journal at that moment, under the caller's content permission: they are not copied into the host's stores |
| `ApprovalRequestedEvent` | Carries a reference to the request, not the arguments |
| Expiry on approve | `ApprovalExpiryAction.Approve` is refused unless `Prism:Agents:Approvals:AllowApproveOnExpiry` is set |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ApprovalPolicyTests` | Unit | each kind of rule · the stricter of two rules wins · a tenant cannot relax a locked rule · a predicate that throws asks for approval · approve-on-expiry is refused without the option (adds to WP-2.2) |
| `ApprovalRequestSpecTests` | Component | the spec holds every field of §4.1 · it is the same after a restart · a caller without the content permission receives it without arguments |
| `ApprovalViewHoldsNoContentTests` | Component | the event and the host-side view of a request hold a reference and no argument, result or message text |

**Coverage:** core thresholds; mutation score at least 70% for the approval logic · **Verify:** `test-unit`, `test-component`, `mutation`

**Done when:** a tool call that policy marks waits instead of running; everything an approver needs is in the spec, and nothing sensitive leaves the journal to produce it.

*Revised 2026-12-24 (WP-4.6; STATUS.md, section 4):* `ApprovalRule` keeps WP-1.1's shape and gains the predicate (`When`, over `ApprovalCall`), the origins, the quorum, the action on expiry, the escalation approvers, the edit, the separation, `Locked` and a reason. The first matching rule (the deployment's, then the agent's) names the approvers, and every other tightens the rest. Screening writes the request's terms with the call (`ApprovalTerms`, migration V0005), and the spec is built from them, the call and the run's record; `IRunControl.GetApprovalRequestAsync` returns it, without the arguments for a caller without `runs.read_content`. A tenant's overrides are evaluated, with no source until WP-4.9. Approval on expiry is refused at start for an agent's rule and by the options' validation for the deployment's. The mutation score was not measured (the shared tree was red).

---

### WP-4.7 — Approvals on Prism AI Workflow

**Requirements:** HIL-2, HIL-3, HIL-9, FLW-4, FLW-5; design 08 §4.2 · **Depends on:** WP-4.3, WP-4.6 · **Size:** XL

**Code** — `src/Prism.Agents.PrismWorkflow` (`Prism.Agents.PrismWorkflow.Approvals`)

| Type | Responsibility |
|---|---|
| Raising from inside the step | A step whose screening returned `NeedsApproval` for one or more calls returns `StepOutcome.Wait` with a `PendingRequest` for each. The node raises an approval for each through `ApprovalGate`, and the instance parks at `AwaitingApproval` (ADR-006). *Revised 2026-12-23 (WP-0.6; STATUS.md, section 4):* with `IApprovalCoordinator.RaiseAsync` and `ApprovalRaiseOptions { IdempotencyKey = <request id>, RaisedByNode = true }`, all approvals of the step first, then one `RequestHaltAsync` (finding N19); after the wake the turn reads the outcomes with `GetOutcomeAsync` (design 08 §4.2) |
| `ApprovalRequestView` | What Prism AI Workflow stores and shows in its queue: identifiers, the tool's name and risk, the reason and the expiry. `ProposedInputJson` holds a reference, not the arguments (finding of design 08 §4.2) |
| Decision path | `IRunControl.DecideAsync` authorises, then calls `IApprovalService.ApplyDecisionAsync`. `Approved` runs the call with the journalled arguments; `ApproveWithModification` runs it with the arguments that `IRunControl.ProposeArgumentsAsync` stored in the journal, after they pass screening again; `Rejected` returns a denial to the model with the approver's reason, through `ApprovalRejectedException` mapped to a result |
| Several approvals in one step | Each call of the step is decided on its own. The step resumes when all are decided, and executes the approved ones only |
| `ApprovalQueue` | Lists pending approvals for a tenant and an approver through `IApprovalStore`, with the filter that hides what the caller may not decide (HIL-9) |
| ~~`AwaitingApprovalSweep`~~ | *Revised 2026-12-23 (WP-0.6; STATUS.md, section 4):* dropped. Finding N13 is closed in Prism AI Workflow, and the probe found no decision lost in 4,000 runs without a sweep (P5) |
| Exactly-once application | A decision is recorded in the journal's tool-call row (`decided_by`, `approval_ref`) under the step's commit rule, so that a decision that arrives twice, or during a restart, is applied once |

**Tests** — `tests/Prism.Agents.PrismWorkflow.Tests`, `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.DurabilityTests`

| Test class | Tier | Cases |
|---|---|---|
| `ApprovalDecisionTests` | Integration | approve runs the call · approve with modified arguments runs the modified call, after screening · modified arguments that fail screening are refused · reject returns a denial that the model reads, and the run continues · two calls in one step, one approved and one rejected |
| `ApprovalQueueTests` | Integration | a pending approval is listed for its tenant · it leaves the list when decided · another tenant's approvals are never listed · the list hides what the caller may not decide |
| `DecisionRacesParkTests` | Durability | a decision that arrives before the instance has parked is not lost · a decision during a restart is applied once · two decisions on one approval: the first wins and the second is refused with `Conflict` · no instance stays `AwaitingApproval` after its last decision (*revised 2026-12-23: was "the sweep resumes an instance left `AwaitingApproval`"*) |
| `LongParkTests` | Durability | an approval decided after a simulated week resumes the run (adds to WP-4.4) |
| `PrismWorkflowProbeTests` | Integration | the probe cases P2, P3, P6, P7, P8 and P10 are kept green as regression tests of what this work package relies on. *Revised 2026-12-23 (WP-0.6; STATUS.md, section 4):* and P4, P5, P15 and P16 |

**Coverage:** adapter thresholds; mutation score at least 70% for the decision path · **Verify:** `test-integration`, `test-durability`, `mutation`

**Done when:** exit criteria 4 and 5 hold; an approver can be shown the exact arguments, change them, and know that what ran is what was approved.

*Revised 2026-12-24 (WP-4.7; STATUS.md, section 4):* the cases are in `tests/Prism.Agents.PrismWorkflow.Tests`, on Prism AI Workflow's in-memory stores; the edit is kept by `IStepJournal.RecordProposedArgumentsAsync` and named by its hash (`ApprovalArguments.Sha256`); the queue is `IApprovalQueue` over the host's `IApprovalQueueSource`; a second decision through `IRunControl` is `run.already_answered`; `TCK-RUNHOST` has an approver-rules group that both hosts pass. The tool result that tells the model an approver changed the arguments, and the simulated week of `LongParkTests`, are not built.

---

### WP-4.8 — Who may decide; expiry, quorum and escalation

**Requirements:** HIL-5, HIL-7, HIL-8; design 08 §4.3, §4.4 · **Depends on:** WP-4.7 · **Size:** L

**Code** — `src/Prism.Agents` (`Prism.Agents.Approvals`), `src/Prism.Agents.PrismWorkflow`

| Type | Responsibility |
|---|---|
| `ApproverRules` | Who may decide a request: the permission `approvals.decide`, the rule's approver set, and `RequireSegregationOfDuties`, which refuses the user who started the run. Checked in `IRunControl.DecideAsync` before the host is called; a refusal is `Forbidden` and is audited as `approval.decision_refused` |
| Expiry | `ApprovalGate.Expiry` from the rule or `Prism:Agents:Approvals:DefaultExpiry`; `ApprovalGate.OnExpiry` applies the action: `Reject` (a denial to the model), `EndRun` (the run ends with `ApprovalExpired`), or `Approve` where the deployment allows it |
| Quorum | `ApprovalGate.RequiredApprovers`: the call runs when the required number of distinct approvers have approved; one rejection rejects |
| Escalation | After the escalation time, the request is offered to the escalation set as well, and the escalation is an event and an audit record. *Revised 2026-12-23 (WP-0.6; STATUS.md, section 4):* by Prism AI Workflow's `ExpiryAction.Escalate` with `EscalationAssignees` and `EscalationWindow` (finding N2 closed, probe P11); `EndRun` is applied by the stepper when the turn receives an `Expired` outcome, since an approval raised from inside a node never dead-stops its instance; segregation of duties is also enforced by Prism AI Workflow from `StartInstanceRequest.InitiatorId` (N1 closed, P2) |
| Caller decisions on the framework surface | `Prism:Agents:Approvals:AllowCallerDecisions` and `PrismRunOptions.Caller`: whether the caller of a framework run may answer the framework's approval content itself |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `ApproverAuthorizationTests` | Integration | a caller without the permission is refused · one outside the approver set is refused · the run's own user is refused under segregation of duties · each refusal is audited and changes nothing |
| `ApprovalExpiryTests` | Integration | each expiry action, with the clock advanced · a decision that races expiry: one of the two applies, never both · approve-on-expiry without the option is rejected at configuration |
| `QuorumAndEscalationTests` | Integration | two of three approve: the call runs after the second · one rejects: rejected at once · the same approver cannot count twice · escalation adds the escalation set and is recorded |
| `PrismWorkflowProbeTests` | Integration | the probe case P11 is kept green |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`

**Done when:** no decision is applied for a caller who may not decide; every expiry action and the quorum behave the same after a restart as before.

*Revised 2026-12-24 (WP-4.8; STATUS.md, section 4):* a refusal by `IRunControl` is `approval.decision_refused` (WP-4.11's code); escalation is audited as `approval.escalated`; expiry on Prism AI Workflow runs on its clock, so the cases use windows of seconds; the cases are in `tests/Prism.Agents.PrismWorkflow.Tests`.

---

### WP-4.9 — A tenant's approval policy

**Requirements:** HIL-10; design 08 §4.5 · **Depends on:** WP-4.7 · **Size:** M

**Code** — `src/Prism.Agents.PrismWorkflow`, `src/Prism.Agents`

| Type | Responsibility |
|---|---|
| `TenantApprovalPolicy` | A tenant's overrides: require approval for a tool or a risk level that the author left autonomous, change approvers and expiry. Stored in the tenant's settings, read through `IApprovalPolicyOverrides` |
| `GatePolicyOverrides` | The bridge to Prism AI Workflow's gate configuration: the run graph's gate is a `Gate<ToolPolicySubject>`, and a tenant's policy can set it to `RequireApproval` or `Autonomous` unless the author marked it `Locked()`. *Revised 2026-12-23 (WP-0.6; STATUS.md, section 4):* Prism AI Workflow's reconciliation keeps a locked gate's assignees and expiry (N4 closed, probe P9); the host adds only the refusal of a gate with no assignee |
| Policy unavailable | When the policy cannot be read, the call needs approval; the event is audited as `policy.unavailable` |
| Policy change | A change is audited as `policy.change` and applies to requests raised after it, not to requests already pending |

**Tests** — `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `TenantApprovalPolicyTests` | Integration | a tenant requires approval where the author did not · a tenant cannot relax a locked rule · two tenants running one agent get their own policies · an unreadable policy asks for approval · a change does not alter a pending request |
| `PrismWorkflowProbeTests` | Integration | the probe case P9 is kept green |

**Coverage:** adapter thresholds · **Verify:** `test-integration`

**Done when:** a tenant's administrator can tighten approvals for an agent without a deployment, and can never loosen what the author locked.

*Revised 2026-12-24 (WP-4.9; STATUS.md, section 4):* `IApprovalPolicyOverrides` is public, answered from `TenantSettings.Approvals` by the core and from the gate configuration then the settings on Prism AI Workflow; `ITenantAdministration.UpdateApprovalPolicyAsync` writes it under `policy.write`. An unreadable policy makes a covered call wait and denies any other, audited as `policy.unavailable`. The cases are in `tests/Prism.Agents.Tests` and `tests/Prism.Agents.PrismWorkflow.Tests`.

---

### WP-4.10 — Questions to the user

**Requirements:** HIL-4; design 08 §4.6 · **Depends on:** WP-4.3, WP-2.9 · **Size:** S

**Code** — `src/Prism.Agents`, `src/Prism.Agents.PrismWorkflow`

| Type | Responsibility |
|---|---|
| The `ask_user` round trip | The verdict `NeedsInput` becomes `StepOutcome.Wait` with a `PendingRequest` of kind input. The instance parks at `AwaitingInput`. `IRunControl.AnswerAsync` checks that the caller is the run's user or holds `runs.answer`, journals the answer as the tool's result, and resumes the run |
| `AlreadyAnswered` | A second answer is refused with `Conflict` |
| The input-requested event | Carries the question, which is model output and is delimited as such for any interface that shows it |

**Tests** — `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `AskUserTests` | Integration | a question parks the run · the answer resumes it and reaches the model as the tool's result · a second answer is refused · another user is refused · the question survives a restart (adds to WP-2.9) |

**Coverage:** core thresholds · **Verify:** `test-integration`

**Done when:** an agent can ask its user a question and wait for days at no cost.

*Revised 2026-12-24 (WP-4.10; STATUS.md, section 4):* the journal keeps `ask_user` with the verdict `input` (migration V0008) and the answer as its result; a second answer is `run.already_answered`; `AskUserTests` is in `tests/Prism.Agents.PrismWorkflow.Tests` and, through the stepper, `tests/Prism.Agents.Tests`.

---

### WP-4.11 — Approvals with the in-process host

**Requirements:** HIL-11; design 08 §4.7 · **Depends on:** WP-4.6, WP-1.8 · **Size:** S

**Code** — `src/Prism.Agents` (`Prism.Agents.Hosting.InProcess`)

| Type | Responsibility |
|---|---|
| `InProcessApprovals` | The same policy, spec, approver rules, expiry and decision semantics as on the durable host, with the pending request held in the in-process host's memory and the decision journalled. `ApprovalOutcome` and `ApprovalDecision` are the shared types |
| Limit stated | A pending approval is lost with the process. The host declares this in its capabilities, and the start-up log says so when approval rules are configured with this host |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `InProcessApprovalTests` | Component | approve, modify and reject behave as on the durable host · expiry with the fake clock · approver rules apply · a callback approver (`ScriptedApprover`) decides inline for tests and samples |

**Coverage:** core thresholds · **Verify:** `test-component`

**Done when:** a developer can exercise approvals with no database, with the same code as production except for one configuration line.

*Revised 2026-12-24 (WP-4.11; STATUS.md, section 4):* `InProcessApprovals` enforces the approver rules, the quorum, the expiry and one escalation, so the host declares `ApproverRules`; `RequestAnswer.DeciderGroups` carries the groups the caller vouches for (`IRunControl` passes the caller's roles), and a refusal is `approval.decision_refused`, audited. A rejection's comment is journalled (`ToolCallDecision.Reason`) and read by the model. The callback approver is `PrismAgentsBuilder.UseInlineApprover`; `AgentTestHost` wires its `ScriptedApprover` to it.

---

### WP-4.12 — Tenancy on the host, and the isolation suite on its tables

**Requirements:** TEN-4, TEN-11, STO-3, STO-8, FLW-1, FLW-3, FLW-6, FLW-7; design 08 §3.10; design 02 §5 · **Depends on:** WP-4.2, WP-3.5, PW-PG, PW-ERASE · **Size:** M

**Code** — `src/Prism.Agents.PrismWorkflow`, `tests/Prism.Agents.IntegrationTests`

| Type | Responsibility |
|---|---|
| Tenant on every host call | Every call to `IInstanceControl`, the launcher and the stores passes the run's `TenantId`; an instance of another tenant is not found |
| PostgreSQL composition | `UsePrismWorkflowHost` with `PrismAI.Workflow.Stores.PostgreSql` and `PrismAI.Workflow.Messaging.PostgreSql`, in the schema `prism_workflow` of the same database as `prism_agents`, so that a deployment needs PostgreSQL and nothing else (STO-3, FLW-3) |
| Schema creation | Prism AI Workflow's own migration is run by `prism-agents migrate` after Prism-Agents' own, under the owner role |
| Erasure | `IRunHost.EraseAsync` and `EraseTenantAsync` call the erasure of `PW-ERASE`, and report what was erased to the deletion operation of WP-3.10 |

**Tests** — `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.SecurityTests`

| Test class | Tier | Cases |
|---|---|---|
| `PostgreSqlOnlyDeploymentTests` | Integration | the whole runtime, with the durable host, runs on one PostgreSQL database and no other service · two schemas, one owner role, one application role |
| `TCK-TENANCY` on `prism_workflow` | Conformance, Security | the isolation suite of WP-3.5 on every table of Prism AI Workflow's schema (FLW-7) |
| The store contract classes of `PrismAI.Workflow.Testing` | Conformance | run here against PostgreSQL as an external check that the stores the host stands on pass their own contract (FLW-1, STO-8) |
| `RowLevelSecurityTests` | Integration | adds the tables of `prism_workflow` |
| `DeletionCompletenessTests` | Security | the cases of WP-3.10 that were waiting for `PW-ERASE`: no instance, checkpoint, approval or event of a deleted session or tenant remains |
| `TwoInstanceTests` | Integration | the cases of WP-4.4 on PostgreSQL stores and messaging |

**Coverage:** adapter thresholds · **Verify:** `test-integration`, `test-security`, `test-conformance -Integration`

**Done when:** the durable host is tenant-isolated in the database to the same standard as `prism_agents`; deletion is complete under both hosts. This work package cannot be closed before `PW-PG` and `PW-ERASE` arrive.

*Revised 2026-12-24 (WP-4.12; STATUS.md, section 4):* the host already named the tenant on every call and erased through `IInstanceEraser` (WP-4.1); this work package adds the PostgreSQL side. Schema creation is the seam `ISchemaMigration` (abstractions), which a host registers with `PrismWorkflowHostBuilder.MigrateSchemaWith` (only the host references `PrismAI.Workflow.Stores.PostgreSql`), and which `prism-agents migrate` runs after `prism_agents` when `--host` names the composition. `TCK-TENANCY` is parameterised by the schema's rules (`TenancySchema.TenantLeadsKey`, `TenantRequired`, `CrossTenantScope`, `CrossTenantScopeWrites`), because `prism_workflow` has its own pair of settings, keys that are not led by the tenant, tables with rows of no tenant and a system scope that writes. The PostgreSQL cases (`PostgreSqlOnlyDeploymentTests`, `PrismWorkflowTenancyConformance`, `PrismWorkflowStoreContractTests`, `PrismWorkflowRowLevelSecurityTests`, `PostgreSqlTwoInstanceTests`, `PostgreSqlDeletionCompletenessTests`) are in `tests/Prism.Agents.IntegrationTests`; the deletion cases on Prism AI Workflow's in-memory stores are `DeletionCompletenessTests` in `tests/Prism.Agents.PrismWorkflow.Tests`. There is no `tests/Prism.Agents.SecurityTests`: the security cases carry the trait `Security`.

---

### WP-4.13 — Durability tests

**Requirements:** STA-2, STA-6, STA-7, STA-13, STA-14, NFR-REL-1, NFR-REL-2; design 13 §10 · **Depends on:** WP-4.4, WP-4.7, WP-3.2 · **Size:** L

**Code** — `tests/Prism.Agents.DurabilityTests`

| Type | Responsibility |
|---|---|
| `FaultInjectingStore` | Decorators over the stores and the host's stores that fail, delay or kill the process after the n-th write, deterministically |
| `WriteEnumerator` | Runs a reference scenario once, records every write in order, and yields one test case for each: kill after that write, restart, resume |
| Reference scenarios | Text only; a tool call; two parallel tool calls; an approval; a question; a handoff (added in phase 7); a context compaction (added in phase 5) |
| `SideEffectLedger` | A tool that records every execution outside the database, so that a repeated side effect is seen |
| `OptionalComponentHarness` | Makes each optional component fail in turn: telemetry export, the audit sink where it is optional, the knowledge connection, a lifecycle handler, the event stream's consumer |

**Tests** — `tests/Prism.Agents.DurabilityTests`

| Test class | Tier | Cases |
|---|---|---|
| `CrashAtEveryWriteTests` | Durability | for every scenario and every write: the resumed run reaches the same result and end reason · no side effect is repeated for a non-idempotent tool · the journal has no duplicate step · the audit chain verifies · no approval is lost or applied twice |
| `StepReplayTests` | Durability | the replay table, driven by real process kills on PostgreSQL (adds to WP-1.5) |
| `OptionalComponentFailureTests` | Durability | with each optional component failing, a run completes and the failure is reported · a required component failing stops the run cleanly (NFR-REL-2) |
| `TCK-RUNHOST` (`Durable` cases) | Conformance | on the Prism AI Workflow host with persistent stores: a run survives a restart at each state · a waiting run resumes after a restart |

**Coverage:** n/a · **Verify:** `test-durability`, `test-conformance -Integration`

**Done when:** exit criteria 1 and 2 hold; the list of enumerated writes is committed, so that a new write that no case covers fails the suite.

*Revised 2026-12-24 (WP-4.13; STATUS.md, section 4):* processes are generic hosts in one test process, each reaching the stores through a gate that kills it at a write (it dies there, writes nothing more and is torn down without a drain); on PostgreSQL each has its own connections to the case's database. The writes enumerated are T1 to T5 of every step of every run of the tree, a child's creation and each checkpoint of the instance, committed in `tests/Prism.Agents.DurabilityTests/enumerated-writes.txt`. The cases on the in-memory stores are category `Durability` (`CrashAtEveryWriteTests`, `InMemoryStepReplayTests`, `InMemoryRestartAtEachStateTests` for `TCK-RUNHOST`'s durable cases, `OptionalComponentFailureTests`, `TelemetryExportFailureTests`, `InMemoryDurableRunHostConformance`); on PostgreSQL, category `Integration` (`PostgreSqlCrashAtEveryWriteTests`, `StepReplayTests`, `PostgreSqlRestartAtEachStateTests`, `CorruptCheckpointOnPostgreSqlTests`, and `PostgreSqlRunHostConformance`, also `Conformance`). No context-compaction scenario; the harness fails a lifecycle handler, the event stream's consumer, the telemetry export and a store write, not the knowledge connection (phase 5) nor the audit trail (never optional).

---

### WP-4.14 — An agent as a node of a business workflow

**Requirements:** PLT-1; design 08 §7 · **Depends on:** WP-4.7 · **Size:** M

**Code** — `src/Prism.Agents.PrismWorkflow`

| Type | Responsibility |
|---|---|
| `AgentNode` | A node for a workflow that a host wrote in Prism AI Workflow: starts a governed run as a child, waits for it without holding the parent's lease, and yields its result or its failure as the node's output |
| `BindAsExecutor` | Binds a `PrismAgent` as a framework executor for a workflow built with the framework's builders |
| Approval surfacing | An approval of the agent's run appears in the same queue as the workflow's own gates, attributed to the agent's run |
| Lineage | The agent's run records the workflow instance as its parent reference, for tracing and audit |

**Tests** — `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `AgentNodeTests` | Integration | a workflow with an agent node completes with the agent's output · the agent's failure is the node's failure with the end reason · an approval inside the agent parks both and resumes both · cancelling the workflow cancels the run |
| `FrameworkAgentCompatibilityTests` | Integration | a `PrismAgent` bound as an executor in a framework workflow (adds to WP-1.12) |

**Coverage:** adapter thresholds · **Verify:** `test-integration`

**Done when:** a business workflow can use a governed agent as one of its steps with one line, and an operator sees one queue of approvals.

*Revised 2026-12-24 (WP-4.14; STATUS.md, section 4):* an activation of `AgentNode` starts the agent's run as an instance of its own (the run graph of section 3.3 of design 08, not a sub-graph inlined in the workflow), through `IAgentRunner` with the new `RunRequest.Tenant`; the workflow waits for it on the node's port `<name>/run`, answered by an internal linker when the run ends, and its exit makes the output or dead-stops the instance with the run's end reason. The lineage is the run's idempotency key `workflow:<instance>/<node>/<ordinal>`, and its identifier `wf-` and the key's SHA-256; an approval's view names the workflow (`ApprovalRequestView.WorkflowInstance`, `WorkflowNode`). The node is made by `WorkflowBuildContext.AgentNode` and wired by `WorkflowBuilder.AddAgentNode`; its input is the user message as text. `BindAsExecutor` is Agent Framework's own, and `FrameworkAgentCompatibilityTests` proves a `PrismAgent` bound with it. `AgentNodeTests` is in `tests/Prism.Agents.PrismWorkflow.Tests`, on Prism AI Workflow's in-memory stores.
