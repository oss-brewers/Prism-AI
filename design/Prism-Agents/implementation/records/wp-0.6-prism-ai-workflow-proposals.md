# WP-0.6 — Proposals to Prism AI Workflow

**Date:** 2026-12-23 · **From:** the probe on Prism AI Workflow ([findings](../../../../products/Prism-Agents/tests/Prism.Agents.PrismWorkflow.Probe/ProbeFindings.md)) ·
**To:** the owners of `Prism-Workflow` and of its change plan, [prism-ai-workflow-changes.md](../../../design-changes/prism-ai-workflow-changes.md)

The probe answered the sixteen questions of [design 08, section 6](../../design/08-run-hosting-and-human-in-the-loop.md#6-the-probe)
against `PrismAI.Workflow` 1.0.0 as packed from the working tree on 2026-12-23, which carries FL-1 to FL-13 except FL-6. None of the
questions on which design 08's approvals depend failed (P2, P5, P6, P15), and the changes FL-4 and FL-11 closed eleven of the eighteen
findings design 08 had listed. Design 08 now uses them ([revised §4.2](../../design/08-run-hosting-and-human-in-the-loop.md#42-the-approval-under-the-prism-ai-workflow-host)).

The probe found three more. None blocks Prism-Agents: each has an interim measure in the host package, marked in code with its number
(design 01, section 3, rule 11), and removed when the item is closed. None is on the critical path of phase 4.

## P-1 (N19) — A node that asks for several approvals

**Observed (P8).** `HostExecutor.RequestApprovalAsync` raises the approval and, when it is pending, calls `IWorkflowContext.RequestHaltAsync`
before it returns null. The run loop can then end the stream and park the instance while the node is still running: the probe saw the
instance leave `Running` before the node returned. A node that loops over its calls and asks for each in turn — the pattern the method's
documentation suggests — raises the second approval beside a park in progress. It worked in every order the probe tried, because the
coordinator wakes an instance only when its last pending approval is settled; but it rests on the timing of the second raise against the
runner's look.

**Proposed.** Either of:

1. `RequestApprovalsAsync(IWorkflowContext, IReadOnlyList<ApprovalAsk>, CancellationToken)`, which raises every approval and then halts
   once, returning the outcomes when all are settled and null otherwise; or
2. a sentence in the documentation of `RequestApprovalAsync`: once it has returned null the node must do nothing more, and a node that
   needs several approvals raises them with `IApprovalCoordinator.RaiseAsync` (`IdempotencyKey`, `RaisedByNode = true`) and then halts.

**Interim measure in Prism-Agents.** The turn raises every approval of a step with `RaiseAsync`, then halts once (design 08 §4.2).

## P-2 (N20) — The outcome of an approval that expires with `Reject`

**Observed (P11).** On `ExpiryAction.Reject` the expiry sweeper sets the approval `Rejected` and records no decision, so
`ApprovalCoordinator.OutcomeOf` returns `State = Rejected` with `DeciderId` and `Reason` null. For `DeadStop` on an approval a node raised,
the outcome is `Expired`, decided by `system:expiry`, with the reason "The approval expired.". A node can tell an expiry from a person's
rejection only by the missing decider.

**Proposed.** For an expiry with `Reject`, return the outcome with `DeciderId = ApprovalCoordinator.ExpiryPrincipal` and the reason
"The approval expired.", as for `Expired`; or record a decision by the expiry principal when the sweeper rejects, as it does for
`AutoApprove`.

**Interim measure in Prism-Agents.** The turn reads a rejection with no decider as "the approval expired".

## P-3 (N21) — A process without the dispatcher does not drain the runs it claimed

**Observed (P12).** The drain (`DrainService`) is registered with the dispatcher. A process that runs without it — design 08's role
`Starter`, which claims interactive runs with `StartInstanceRequest.ClaimImmediately` or `DispatcherService.TryClaimAsync` — has no
drain. On `StopAsync` a run it claimed goes on under its lease; when the process exits, the `DispatcherService` singleton is disposed, the
run is cancelled in the middle of its superstep, and the next process repeats that superstep. With a hook that calls
`DispatcherService.StopClaiming()` and `RequestYieldAll()` and waits for `RunningCount` to reach zero, the run yields at the boundary as it
does under the drain.

**Proposed.** Register the yielding part of the drain whenever the runtime is registered — for example a `Drain` switch in
`BackgroundServiceSelection` that is on by default and independent of `Dispatcher` — so that a run claimed directly yields on stop in
every process role.

**Interim measure in Prism-Agents.** The host package registers that hook in the `Starter` role (design 08 §3.8).

## P-4 (PW-FL4) — A resumed run whose request was answered as it was raised can wait for ever

*Added 2026-12-24 by WP-9.7, from the integration pass of 2026-12-23 (STATUS.md, section 3).*

**Observed (P5, under load).** About one run in 4,000 of a port approval, inside the superstep and before the park alike, never ends: the
instance parks, is woken by the decision (`request.answered`), resumes, runs its last superstep to `workflow.output`, and then stays
`Running` under the replica's lease, which the dispatcher keeps renewing, so no sweep or other replica takes it. A heap dump shows
`WorkflowRunner.PumpAsync` awaiting the engine's event stream while the engine's `StreamingRunEventStream.RunLoopAsync` is idle: the
runner's second pass of `do … while (answered)` (`HandleRequestAsync` answered the resumed request as it was raised) watches a run that has
already gone idle, and `WatchStreamAsync(blockOnPendingRequest: false)` never ends.

**Proposed.** In `WorkflowRunner`, do not start a second watch of a run that has gone idle: check the run's status (or the engine's idle
signal) before watching again, or let the engine signal idleness to a watcher that arrives after it went idle.

**Interim measure in Prism-Agents.** None that is safe from outside the runner; the case is listed as open (`PW-FL4`, STATUS.md section 2).

## P-5 (PW-WAKE) — A decision or an answer and its wake are two writes

*Added 2026-12-24 by WP-9.7.*

**Observed (`RestoreTests`, then `LostWakeTests`).** `ApprovalCoordinator.ApplyDecisionAsync` stores the decision and then, in a second write,
moves the instance from `AwaitingApproval` to `Dispatchable`; `InstanceControlService.RespondAsync` does the same for an answer and
`AwaitingInput`. A process that stops between the two writes, or a backup taken between them and restored, leaves a settled approval or an
answered request beside an instance that is still parked, and a parked instance with no lease is never claimed: the run waits for ever.

**Proposed.** Wake in the transaction that records the decision or the answer, or have the dispatcher sweep for parked instances with no
lease whose approvals are settled or whose requests are answered.

**Interim measure in Prism-Agents.** `ParkedRunWakeSweep` in the run host does that sweep for agent run graphs (STATUS.md, section 4).

## Notes, not proposals

- **Escalation adds, it does not hand over.** On the first expiry of an `Escalate` approval its assignees become the union of the
  assignees and the escalation assignees (`ApprovalCoordinator.EscalateAsync`); the CHANGELOG says the approval is "handed to" the
  escalation assignees. Design 08 accepts the union (HIL-8 asks that someone else can decide, not that the first approvers cannot). The
  CHANGELOG's wording could say so.
- **There is no `PrismAI.Workflow.Abstractions` package.** The reference table of plan 00 §3.1 lists it for `Prism.Agents.PrismWorkflow`;
  everything the host needs is in `PrismAI.Workflow`. Plan 00 is corrected; no change is asked of Prism AI Workflow.
- **The approval routes return no input** (`ApprovalDto`), and the view a node gives is copied into `approval.requested`. Design 08 relies
  on both: the view holds a hash of the arguments, and an approver reads the request from Prism-Agents. No change is asked.
