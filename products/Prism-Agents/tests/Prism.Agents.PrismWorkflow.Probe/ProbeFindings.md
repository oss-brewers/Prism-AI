# The probe on Prism AI Workflow — findings

Work package 0.6 ([plan](../../../../design/Prism-Agents/implementation/01-phase-0-foundations.md)) asks each question P1 to P16 of
[design 08, section 6](../../../../design/Prism-Agents/design/08-run-hosting-and-human-in-the-loop.md#6-the-probe) of Prism AI Workflow,
with a test that runs against it. This file records the answers, the test that gave each, and what each means for design 08 and for the
findings N1 to N18 of its section 5. The statements themselves are in [results/1.0.0/summary.txt](results/1.0.0/summary.txt), which
`PrismWorkflowProbeTests` compares with every run.

**Date:** 2026-12-23. **Against:** `PrismAI.Workflow` 1.0.0 as `./build.ps1 workflow-feed` packs it from `products/Prism-Workflow/` — the working
tree, which carries Prism AI Workflow's changes FL-1 to FL-13 except FL-6 (its CHANGELOG, "Unreleased"), not yet committed — on
Microsoft Agent Framework 1.29.0 and .NET 11. Design 08 was written from commit `1a52965`, before those changes; that is why most of the
differences below are good news.

## How the probe works

| Part | What it is |
|---|---|
| `ProbeRunGraph` | The graph of design 08 §3.3: `start`, a `turn` that advances one step per superstep and loops on itself, the request port `input`, `finish`, and one `Gate<ToolPolicySubject>("tool:<name>")` per tool that no edge reaches. In the **port** shape it also has the port `decisions`, as design 08 §4.2 was written. |
| `ProbeStepper` | The scripted stand-in for `IRunStepper`, with the stores of Prism-Agents it relies on: a journal of committed steps (the commit is conditional on run and step) and recorded model responses. It counts advances and model calls per step. |
| `ProbeHost` | `ProbeStores` is one set of Prism AI Workflow's in-memory stores, shared. `ProbeReplica` is one process embedding Prism AI Workflow as design 08 §3.1 does: the stores registered first, `AddWorkflowHost`, background services by role, `MapWorkflowApi` never called, a generic host that starts and stops. Two replicas over one `ProbeStores` are two processes over one database: each has its own dispatcher, drain, sequencer, runners, coordinator and control service. `Kill()` stops a process abruptly (its services are disposed without a drain); `StopAsync()` stops it gracefully. |
| `DecisionBridge` | Design 08 §4.2, step 5, for the port shape: on `workflow.waiting`, answers the `decisions` request once every approval of the round is settled. |
| Shapes | **Port**: design 08 §4.2 as written — `IApprovalCoordinator.RaiseAsync`, the port `decisions`, the bridge. **Node**: Prism AI Workflow's approval raised from inside a node (FL-4) — the turn raises each approval with `ApprovalRaiseOptions { IdempotencyKey = <request id>, RaisedByNode = true }`, halts once, and is delivered its message again with the outcomes once every approval is settled. The approval cases run in both. |

Run it with `./build.ps1 test-integration -Project Prism.Agents.PrismWorkflow.Probe` or `./build.ps1 probe -Integration`, after
`./build.ps1 workflow-feed`. It takes about four minutes, most of it P5's 4,000 runs; `PRISM_PROBE_REPETITIONS` lowers the count for a
quick local run. `PRISM_UPDATE_SNAPSHOTS=1` rewrites the record of the blocks it runs.

## The answers

"Matches" says whether the answer is what design 08 (2026-12-22) assumed. Where it is not, the last column says what changed; the
changes are made in design 08, marked *Revised 2026-12-23 (WP-0.6)*, and logged in `STATUS.md`, section 4.

| # | Question | Answer | Test | Matches | Consequence |
|---|---|---|---|---|---|
| P1 | One checkpoint per step, and a second process resumes from the latest? | **Yes.** Three checkpoints when step 3 begins (start, steps 1 and 2); after process A is killed in step 3, process B's first advance is step 3; steps 1 and 2 were advanced and modelled once each; `workflow.started` says `resumed: true` | `P1_a_turn_loop_…` | Yes | STA-1 and STA-2 confirmed |
| P2 | An approval raised by a host executor under a subject of its own reaches the queue with assignees, quorum and expiry? | **Yes**, in both shapes. `QueryPendingAsync` returns it under `tool:refund`; a non-assignee is `Forbidden`. Beyond the question: the initiator is now recorded, so segregation of duties refuses the user the run acts for (**N1 closed**); another tenant's decision is `NotFound` and every refusal is audited (**N3 closed**). The view the node gives is stored as the proposed input and copied into `approval.requested`, live and stored; `ApprovalDto` has no input member | `P2_a_host_executor_…`, `P2_the_view_of_an_approval_…` | Yes | The **approval view by reference stays**: anything in the view reaches the event history, and the approval routes still return no input |
| P3 | The run parks as `AwaitingApproval` while approval and request are pending? | **Yes.** One `workflow.waiting` with `AwaitingApproval` and reason `approval`, no lease. In the node shape there is no request at all | `P3_…` | Yes | — |
| P4 | After the decision the run parks again on the request, and the claimant stores `workflow.waiting`? | **Port: mostly** — usually the claim after the decision parks the run again as `AwaitingInput`, the claimant stores that `workflow.waiting`, and the bridge answers within a second; in about one run in ten the bridge, handling the first `workflow.waiting`, already sees the decision and answers at once, and since `RespondAsync` now wakes an instance parked on an approval the run resumes without the second park. Either way the request is answered once and nothing waits for a sweep. **Node: there is no second park** (**N12 closed**): the decision makes the instance `Dispatchable`, and the turn receives the outcome on its next delivery | `P4_…` | Port yes; node shows it is unnecessary | **Design change:** the node shape. The port `decisions`, the decision bridge (§4.2 steps 4–5) and the status row "`AwaitingInput` on `decisions`" go |
| P5 | A decision that lands before the park is kept? | **Yes, both windows, both shapes, 1,000 times each**, with no sweep running: a decision between the raise and the end of the superstep, and one between the runner's look for pending approvals and its park. The runner parks on an approval it halted on and looks again after the park (**N13 closed**); a decision taken while the runner holds the instance leaves it `Running` under its lease (**N14 closed**) | `P5_…` | Better than assumed | **The sweep for N13 is dropped** |
| P6 | A rejection reaches the turn as data? | **Yes**, both shapes: not `DeadStopped`; the call's result is the rejection with the decider and the comment; the run continues | `P6_…` | Yes | FLW-5 met (by `RaisedByNode` in the node shape) |
| P7 | The same subject approved again in a later step? | **Yes**, both shapes: a second approval under `tool:refund`, and the run waits for its own decision | `P7_…` | Yes | — |
| P8 | Several approvals in one step resume once, after the last? | **Node: yes**, in all six orders of two approvals and a rejection; each call has one result. **Port with the gate's default `OnRejection = DeadStop`:** a rejection before the last decision wakes the instance early; it re-parks as `AwaitingApproval` (approvals are still pending) and still resumes once, at the cost of a claim. With `ReturnToNode` it waits for the last. **New finding (N19):** `RequestApprovalAsync` asks the run to halt before it returns, and the run can park while the node is still running | `P8_several_…`, `P8_RequestApprovalAsync_…` | Node yes | **Design rule:** the turn raises every approval of a step with `RaiseAsync`, then halts once; it does not call `RequestApprovalAsync` per call |
| P9 | A `Gate<T>` declaration with no incoming message is listed, and a tenant's policy is accepted, returned and applied? | **Yes.** Listed as configurable (the locked one as locked); a policy is accepted, `FindAsync` returns it, and the next call of the tool waits. Relaxing an unlocked rule works; relaxing a locked one is refused, and a policy that reached the store anyway is reconciled back. A locked gate keeps its assignees and expiry (**N4 closed**). A turn bound with `UngatedNode` takes no policy and is listed as not configurable (**N16 closed**); bound with `Node`, as design 08 had it, a policy is accepted | `P9_…` | Yes | **Design change:** `start`, `turn`, `finish` are bound with `UngatedNode`; the `IGateConfigurationService` decorator and the host's extra floors for assignees and expiry action go |
| P10 | `ApproveWithModification` delivers the modified input unchanged? | **Yes**, byte for byte, both shapes; refused as `InvalidModification` where the gate does not allow it | `P10_…` | Yes | The hash-only edit of §4.2 works as designed |
| P11 | Expiry with `Reject` wakes the run; with `DeadStop` ends it? | **Reject: yes**, both shapes — the approval ends `Rejected` and the run continues with "the approval expired" (the outcome has no decider and no reason, N20). **DeadStop: port yes** (`DeadStopped`, `ApprovalExpired`); **node no** — an approval raised from inside a node never dead-stops the instance: the node receives `Expired` (decider `system:expiry`). Escalation now hands the approval to the escalation assignees, which join the approvers, and extends it once by the escalation window (**N2 closed**) | `P11_an_expiry_…`, `P11_an_escalating_…` | Reject yes; DeadStop differs in the node shape | **Design change:** `EndRun` is applied by the host (the turn ends the run failed with `approval.expired`); escalation uses `ExpiryAction.Escalate`, and the host's second approval goes |
| P12 | The turn's wait at shutdown leaves the run claimable at a step boundary? | **Yes, without the wait.** The drain asks every run to yield (FL-11): the step in flight finishes, the run parks `Dispatchable` at the checkpoint just committed (`workflow.yielded`), and the stop returns as soon as the step ends; another process resumes at step 5 and no step runs twice (**N8 closed**). A process **without the dispatcher** (role `Starter`) has no drain: a stop leaves a directly claimed run running until the process exits, and then it is cancelled mid-step; a hook that calls `DispatcherService.RequestYieldAll()` and waits makes it yield like the drain | `P12_…` | Better than assumed | **Design change:** the turn's wait on `ApplicationStopping` goes; the `Starter` hook stays, as `RequestYieldAll` (N21) |
| P13 | `llm.delta` and `llm.completed` from a host executor reach a live reader and the store as §3.6 says? | **Yes.** The delta is delivered live with sequence 0 and not stored; the completion is stored and delivered; `NotifyAsync("step.completed")` is stored as `custom.step.completed`; stored sequences are gap-free from 1 | `P13_…` | Yes | — |
| P14 | Does the run host pass `TCK-RUNHOST`? | **Not answerable yet:** the suite (WP-1.8) and `PrismWorkflowRunHost` (WP-4.1) do not exist. The probe answers what the engine decides for each group: the run id is the idempotency key (a second start is `Duplicate`; eight concurrent starts make one instance); sequences are gap-free from 1; cancel while running (the step observes it) and while parked; suspend while parked (a decision does not wake a suspended run); a turn that suspends its own instance as its last act (design 08 §3.3, *read, not run* — now run, and it holds); another tenant's control calls are `NotFound`; a retryable failure is advanced again with the same cursor; a failed end is not retried | `P14_…` | Yes, as far as it goes | *Answered 2026-12-24 (WP-9.7):* yes. `TCK-RUNHOST` passes on `PrismWorkflowRunHost`: in memory (`InMemoryDurableRunHostConformance`, `PrismWorkflowRunHostConformance`) and on PostgreSQL 15 to 18 (`PostgreSqlRunHostConformance`, 21 cases, none skipped), with the durable cases (a restart at each state, a stop in a step) that the in-process host skips |
| P15 | Is the sweep's transition safe? | **Yes.** An instance left `AwaitingApproval` with its decision stored and no wake is claimed after the transition and continues, in both shapes; the same transition made while a runner holds the instance lets a second process enter the step, and the conditional step commit keeps each step committed once | `P15_…` | Yes | Safe, and **not needed** (P5): the sweep is dropped |
| P16 | A replayed superstep finds the approval it raised? | **Yes with the idempotency key** (node shape, and port with `Keyed`), and with the host's own lookup (`AdoptByView`): one approval per call after a process is killed between the raise and the end of the superstep. A plain raise creates a second (N17 as read). `RaiseAsync` now takes a key (**N17 closed**) | `P16_…` | Yes | **Design change:** the lookup by view becomes the idempotency key |

## The findings of design 08 §5 after the probe

| # | State after the probe | Interim measure in design 08 |
|---|---|---|
| N1 | Closed (FL-4): the initiator is recorded on the start request and on each approval; segregation of duties refuses it (P2) | The host's after-the-fact check: **dropped**; the start request carries `InitiatorId` |
| N2 | Closed (FL-4): escalation adds the escalation assignees and extends the window once (P11) | The host's second approval: **dropped** |
| N3 | Closed (FL-9): the control and approval services take the caller's tenant; a refused decision is audited (P2, P14) | The tenant check in `IRunHost` stays as defence in depth; the host's own audit of a refusal: **dropped** |
| N4 | Closed (FL-4): a locked gate's assignees, quorum, expiry and expiry action are a floor (P9) | The host's extra floors: **dropped**; "an effective gate with no assignee is refused" stays |
| N5, N6, N7, N9, N10, N15, N18 | Not probed: N5, N6 and N9 are store and retention behaviour (FL-1, FL-5; the store contracts of `PrismAI.Workflow.Testing`, which WP-4.12 runs on PostgreSQL); N7's order (wake before audit) is in `ApprovalCoordinator` and covered by P5's windows; N10, N15 and N18 are options, lifetime and routes | Unchanged until their work packages; N18's "the approver's view comes from Prism-Agents" stays (P2) |
| N8 | Closed (FL-11): the drain yields every run at a superstep boundary (P12) | The turn's wait: **dropped**. The `Starter` hook stays (N21) |
| N11 | Unchanged: a request port has no expiry | The host's sweep for questions with a time limit stays |
| N12 | Closed (FL-4): an approval raised from inside a node resumes the node with its outcome; no request port (P4) | The port `decisions` and the decision bridge: **dropped** |
| N13 | Closed (FL-4): the runner parks on an approval it halted on and looks again after the park (P5, 4,000 runs) | **The sweep: dropped** (P15 shows it would be safe, P5 that it is not needed) |
| N14 | Closed (FL-4): a wake moves only a parked instance (P5) | None was needed |
| N16 | Closed (FL-11): `UngatedNode` (P9) | The `IGateConfigurationService` decorator: **dropped** |
| N17 | Closed (FL-4): `RaiseAsync` takes an idempotency key (P16) | The lookup by view: **replaced by the key** |

New findings, each with a proposal in
[records/wp-0.6-prism-ai-workflow-proposals.md](../../../../design/Prism-Agents/implementation/records/wp-0.6-prism-ai-workflow-proposals.md):

| # | Found by | Consequence | Interim measure |
|---|---|---|---|
| N19 | P8 | `HostExecutor.RequestApprovalAsync` asks the run to halt before it returns: the run can park while the node is still running, so a second call raises its approval beside a park in progress | The turn raises every approval of a step with `IApprovalCoordinator.RaiseAsync` (key, `RaisedByNode`) and halts once, after the last |
| N20 | P11 | An approval that expires with `Reject` ends `Rejected` with no decider and no reason, so a node tells it from a person's rejection only by the missing decider | The turn reads a rejection without a decider as "the approval expired" |
| N21 | P12 | A process without the dispatcher has no drain: a run it claimed directly (`ClaimImmediately`, `TryClaimAsync`) neither yields nor is released on stop, and is cancelled mid-step when the process exits | The host package registers a hosted service in the `Starter` role that calls `DispatcherService.StopClaiming()` and `RequestYieldAll()` and waits for `RunningCount` to reach zero |

## What the probe did not cover

- **A database.** The questions that need two processes ran over one set of in-memory stores shared by two processes in one test process,
  not over SQL Server or PostgreSQL in a container as the plan said. The in-memory stores pass the same store contracts as the PostgreSQL
  ones, and the claim, the lease and the conditional transitions are the stores' own; but cross-process messaging (the control channel,
  the notification bus) was the in-memory one. Running P1, P12, P14's cancellation and P16 on `PrismAI.Workflow.Stores.PostgreSql` and
  `.Messaging.PostgreSql` is left to WP-4.12 and WP-4.13, which compose them (STATUS.md, deviation of WP-0.6).
- **`TCK-RUNHOST`** (P14), as above.
- **A released Prism AI Workflow.** The answers are of the working tree as packed on 2026-12-23. When Prism AI Workflow is committed and
  released, the record is checked again by re-running the probe at the released version (`results/<version>/summary.txt`).
