# WP-3.14 — Prism Workflow as a workflow host: probe report

> **Re-run on 2026-12-12 against Flowline 1.1.0: all four conditions of ADR-028, third point, now hold.** See section 6. Sections 1 to 5 are the first run, on 1.0.0, as written then.

**Date:** 2026-11-28 · **Status:** measured, awaiting review · **Verdict:** three of the four conditions of ADR-028, third point, hold today and one does not. Prism Workflow restores from nuget.org (`OssBrewers.Prism.Workflows` 1.0.0, MIT), loads beside the platform on the pinned framework, and runs workflows it first hears of after start-up. But it cannot answer a framework request port, it replays a re-claimed instance from its input instead of its last checkpoint, and it does not store agent updates. Each gap is a bounded change to Prism Workflow, listed in section 3. **Recommendation:** keep the provider in the plan (WP-6.18, release R3) on the condition that those changes land in Prism Workflow first; do not withdraw it, and do not plan WP-6.18 in detail until they have.

This folder is a throw-away probe. It is not in the solution, nothing in the product references it, and none of its code is meant to be kept. It restores Prism Workflow from nuget.org as the package `OssBrewers.Prism.Workflows` 1.0.0, whose informational version names commit `d315645` (2026-11-25) of `oss-brewers/Prism-Workflow`, and takes its other package versions from the solution's central list, so that it runs on the framework this repository pins. The package version is the spike's own (`VersionOverride`): the product pins no Prism Workflow version yet.

## 1. What was built

| Part | Where | Content |
|---|---|---|
| Harness | `Harness.cs` | `SharedStores`: Prism Workflow's in-memory instance, event, approval, gate-policy, log, audit, blob and checkpoint stores, created once and registered in every replica, as a shared database would be. `Replica`: Prism Workflow's runtime (`AddWorkflowHost`) in a plain service provider, with no web host and no routes; with or without its background services; `DriveAsync` claims and runs through the dispatcher's `PollOnceAsync` |
| Workflows | `Workflows.cs` | `CanvasSource`, an `IWorkflowDefinitionSource` that makes a workflow from its name when first asked, as the platform's definitions are versions in its database. Four shapes, built the way the canvas compiler builds graphs, from raw framework executors bound with `Node(Executor)`: a start node raising its own `ExecutorEvent`s, a conditional edge, a fan-out with a barrier (`canvas-…`); a prompt node and a `ChatClientAgent` on a scripted chat client (`agent-…`); a request port (`ask-…`); a gated executor, alone (`gated-…`) and after a node (`prepared-…`) |
| Questions | `Questions.cs` | One test per question of design document 04, section 6.7, and one more (`Q2b`) for what question 2's "resumes and recovers" turned up. A test that finds a limit asserts the limit as found, so it passes while Prism Workflow is as it is and fails when Prism Workflow changes |

Run it from `Prism-RAG/` with `dotnet test --project spikes/prism-workflow/PrismWorkflowSpike.csproj`. All ten tests pass; the run takes about 80 seconds, most of it the latency measure of question 6.

## 2. The nine answers

| # | Question | Answer | Condition of ADR-028 |
|---|---|---|---|
| 1 | One copy of the framework | **Yes.** With Prism Workflow and the platform's agent contracts loaded, one `Microsoft.Agents.AI.Workflows` (1.28.0+924a6e5), one `Microsoft.Agents.AI` (1.28.0) and one `Microsoft.Extensions.AI.Abstractions` are in the process. Prism Workflow asks for `Microsoft.Extensions.AI.Abstractions` 10.11.0; the platform's pin (11.0.1) wins and Prism Workflow runs on it | Targets .NET 10 and the pinned framework: **met** (`net10.0`, `AgentFrameworkVersion` 1.28.0) |
| 2 | Workflows not known at start-up | **Yes.** `AddWorkflowSource(IWorkflowDefinitionSource)` resolves a name the first time it is started, per replica, with single-flight lookups and a cache; an unknown name answers `UnknownWorkflow`. Two replicas on shared stores each resolve it once. Gate policies are keyed by workflow name and version, so a canvas version is a workflow version and its gates follow it. **But** (`Q2b`): a re-claimed instance starts its graph again from its input. `WorkflowRunner` declares `_latestCheckpointId` and never assigns it, so `LatestCheckpointId` stays empty and a claim after an approval, a retry or a crash replays every node, side effects included; only an operator's explicit resume from a named checkpoint uses one | A workflow not registered at start-up can be run: **met**; recovery from a checkpoint: **not met** (see 3.2) |
| 3 | Raw framework executors | **Yes.** Their own events are stored as `custom.<kebab-name>` (here `custom.node-touched`) with `{executorId, eventType, data}`, in order, and the stored sequence has no gap. A gate can be put on a raw executor: `Node(executor, gate => …)` parks the instance in `AwaitingApproval` before the executor runs, and an approval lets it go on | Executors and their events: **met** |
| 4 | Agent updates | **Yes, streamed only.** A `ChatClientAgent` bound with `BindAsExecutor` raises one `agent.update` per update, token by token, in order, on the notification bus; the final `agent.response` is stored. The updates are `StreamOnly`, with sequence 0, and never stored, so an observer that joins late or reconnects cannot replay them | Events as the kit demands: **not met** for agent updates (see 3.3) |
| 5 | Request ports | **Suspends, but cannot be answered.** A framework `RequestPort` stores `request.pending`, sets the instance to `AwaitingInput` and releases its lease, so no replica holds it. Prism Workflow has no way to give the answer: `IInstanceControl` has cancel, restart, resume, retry-now, suspend and resume-suspended, and nothing in the library sends an `ExternalResponse`; the only way out of `AwaitingInput` is a domain-event wait. The reply on a second replica could therefore not be tried | Request ports as the kit demands: **not met** (see 3.1) |
| 6 | First event of an interactive start | **Too slow through the dispatcher; immediate with a local claim.** A start only writes a `Pending` row; the idle dispatcher claims every 0.5 to 1.5 s. Over 20 starts after an idle pause: median 532 ms (31 to 1,266 ms) in one run, 670 ms (125 to 1,261 ms) in another. Claiming at once on the replica that started it (`PollOnceAsync` right after the start): a median of 0 to 1 ms (never above 1 ms) to the first stored event, on the developer machine | The 150 ms target holds only if the provider claims an interactive start itself (see 3.4) |
| 7 | Child runs | **Yes.** A start with the same idempotency key returns `Duplicate` and the first instance, also from another replica on the shared store; the key is a tenant's, so another workspace's key does not collide | — |
| 8 | Runtime without its interface | **Yes for HTTP; all or nothing for background work.** Without `MapWorkflowApi` there are no routes, and with no web host nothing listens. Without `AddBackgroundServices` no hosted service runs. With it, six run together: `DispatcherService`, `ExpirySweeperService`, `DomainEventDispatcher`, `DomainEventWaitSweeper`, `RetentionService`, `DrainService`; there is no switch per service. The core package still carries the `Microsoft.AspNetCore.App` framework reference, which the platform's hosts have anyway | — (see 3.5) |
| 9 | Package and licences | **Yes.** Prism Workflow is published on nuget.org as `OssBrewers.Prism.Workflows` 1.0.0 (the publishing workflow of its repository, by trusted publishing), and the spike restores it from the solution's feed configuration, which lists nuget.org alone; the restore record shows it as a package, not a project. The package is MIT, and so are its dependencies: `JsonSchema.Net` 7.3.4, `Microsoft.Agents.AI.Workflows` 1.28.0, `Microsoft.Extensions.AI.Abstractions` 10.11.0; all are on `build/permitted-licences.txt`. The contract kit (`OssBrewers.Prism.Workflows.Testing`) is not published, which the provider does not need | Restorable from a feed without a credential: **met** |

## 3. What Prism Workflow would need

| # | Change | Why | Size |
|---|---|---|---|
| 3.1 | A reply to a request port: an `IInstanceControl` (or approval-service) operation that takes the request id and the answer, stores it, moves the instance from `AwaitingInput` to `Dispatchable`, and on the next claim resumes from the checkpoint with the `ExternalResponse` sent; a second reply to an answered request changes nothing | `ReplyAsync` of the port has nothing to map to; user-input nodes and tool approvals both depend on it | Medium |
| 3.2 | Record the latest checkpoint the engine made (`SuperStepCompletedEvent` carries it) on the instance, and resume from it whenever the instance is claimed again | Without it every recovery, retry and approval replays the graph from its input: nodes before a gate run twice, as `Q2b` shows, which breaks the kit's "a resume does not run it again" | Small |
| 3.3 | Optionally store agent updates (a delivery of `StreamAndLog` for them, per workflow), with sequences | The port's history is stored before it is delivered and can be replayed after a sequence; streamed-only tokens are lost to a client that reconnects | Small |
| 3.4 | A launch that claims at once on the starting replica, for interactive starts, the dispatcher remaining for the rest | The first event of a chat or a playground run must come within 150 ms, the acceptance of question 6 | Small; the provider can do it with `PollOnceAsync`, but a targeted claim of one instance is cleaner |
| 3.5 | A switch per background service, or at least the dispatcher apart from the sweepers | Design 04 runs the dispatcher only on hosts with the `runs` role; the sweepers belong to the `scheduler` role | Small |
| 3.6 | *Done.* Published to nuget.org as `OssBrewers.Prism.Workflows` 1.0.0; the provider's plan takes that id | Condition 4 of ADR-028 | — |

Two things were not needed: Prism Workflow's registry already resolves workflows at run time, and its stores already share across replicas through their contracts, so a PostgreSQL implementation of the six stores inside the plugin (design 04, section 6.7) remains the plan.

## 4. What the port would need

The answers ask for no change to `IWorkflowHost` itself. The mapping of design 04, section 6.7 changes in three places:

| Port | Change to the mapping |
|---|---|
| `StartAsync` of an interactive run | The launcher, then a claim of that instance on the same replica (3.4), not the dispatcher's next poll |
| `ReplyAsync` | Prism Workflow's reply operation (3.1); until it exists the provider cannot pass `TCK-WORKFLOWHOST`'s request cases and must not be shipped (ADR-028, consequences) |
| `ObserveAsync` | The event store after a sequence, followed by the notification bus, as planned, with agent updates stored (3.3); until then a late observer misses the tokens of a run in progress |

## 5. Recommendation on ADR-028, third point

Conditions 1, 2 and 4 hold. Condition 3 (request ports, resumption and stored agent updates) does not, today, and depends only on changes to Prism Workflow that its owner controls, of which none is large. The recommendation is to keep the record as it stands, with WP-6.18 conditional on changes 3.1, 3.2 and 3.3 (and 3.4 and 3.5, which the provider could work around), and to run this probe again against the Prism Workflow version that has them before WP-6.18 is planned in detail. If the owner decides Prism Workflow will not take them, a new record withdraws the provider and keeps the port, as ADR-028 says.

## 6. Re-run on 2026-12-12, against Flowline 1.1.0

**Verdict: conditions 1, 2, 3 and 4 of ADR-028, third point, hold.** WP-6.18 can be built.

Flowline 1.1.0 carries the five changes of section 3. They were made on a branch of Prism Workflow's repository (`host-platform-changes`, commits `94e612f`, `f4e5aa4` and `4e9e7c2`, from `2055fd7`; the package was packed from `4e9e7c2`), which is not merged, tagged or published: the owner decides on publication. The package was packed from that commit into a local folder feed, and `nuget.config` maps the two Prism Workflow packages to that folder for now (section 6.3). Prism Workflow's own suites pass on the branch: 854 unit, 345 integration, 361 DSL, 7 chaos, 105 store-contract (SQL Server container) and 40 broker (Redis and RabbitMQ containers) tests.

The questions were changed where 1.0.0 had a limit, so that each now asserts what 1.1.0 does: Q2b, Q4, Q5, Q6 and Q8, and Q9 for the version. All ten tests pass (about 45 seconds, most of it question 6).

### 6.1 What changed in Prism Workflow, and what the probe now finds

| # of section 3 | Flowline 1.1.0 | Probe |
|---|---|---|
| 3.1 A reply to a request port | A request the engine raises is recorded in a new store, `IExternalRequestStore` (in memory, SQL Server, and a contract in the testing package), announced once as `request.pending` with its data, and the instance parks in `AwaitingInput` with no lease. `IInstanceControl.RespondAsync` stores the answer, writes `request.answered` and wakes the instance; one answer wins. The next claim, on any replica, resumes from the checkpoint that holds the request, and the run takes the answer as the engine raises the request again. An answer that lands before the run has parked still wakes it. Events written outside the run (a cancel, a decision, an answer) take their sequence after the stored ones, so a replica that never ran the instance writes no duplicate | Q5: answered on the second replica, the run completes with the answer; the node before the port ran once; a second answer from either replica is `AlreadyAnswered`, one after completion `AlreadyTerminal`; the sequence is gap-free across both replicas |
| 3.2 Resume from the latest checkpoint | The runner writes each committed checkpoint on the instance; an approval, an answer, a retry and a lost lease all resume from it. A run told to stop (lost lease, cancel, shutdown) no longer writes an outcome: before, the engine's quiet end of stream was taken for a finished graph | Q2b: after the approval the node before the gate ran once (twice on 1.0.0) and the instance names its checkpoint |
| 3.3 Stored agent updates | `NotificationPolicy.LogAgentUpdates` stores `agent.update` with sequences; every update carries its contents with their types (text, reasoning, function call and result); a `custom.*` event also carries the event's own public properties | Q4: every update streamed and stored, in order, with sequences and contents; the whole stream gap-free |
| 3.4 A claim on the starting replica | `StartInstanceRequest.ClaimImmediately`, and `DispatcherService.TryClaimAsync` for one instance; the claim is the store's optimistic transition, so it races the polling replicas safely | Q6: first stored event after a start with `ClaimImmediately`, 20 starts: median 1 ms, maximum 2 ms. The idle dispatcher alone: median 370 ms in one run and 608 ms in another (1 to 1,220 ms), so the provider claims interactive starts itself |
| 3.5 A switch per background service | `AddBackgroundServices(select)`: dispatcher (with its drain), approval expiry, domain events, domain-event waits, retention, each on unless switched off | Q8: a host with only the dispatcher runs `DispatcherService` and `DrainService`; one without it runs the sweepers and no dispatcher |

Further changes came out of building the provider. In the first commit: the `workflow.waiting` event, written when a run parks (status, reason, the requests it waits for, its checkpoint), which gives the port its `run.suspended`; and the event properties on `custom.*`, which carry the step, port and duration of the platform's node events. In `f4e5aa4`: a run told to stop now cancels the engine too, which before went on running on the replica that had lost the instance. In `4e9e7c2`: each checkpoint is recorded on the instance as the engine commits it, not when the run loop, which lags, reaches the superstep's completion; without it a replica killed just after a superstep left the previous checkpoint behind, and `TCK-WORKFLOWHOST`'s take-over case ran the finished superstep again.

### 6.2 The conditions of ADR-028, third point

| Condition | First run (1.0.0) | Re-run (1.1.0) |
|---|---|---|
| 1. Targets .NET 10 and the pinned Agent Framework version | Met | **Met** (Q1: one copy of `Microsoft.Agents.AI.Workflows` 1.28.0) |
| 2. A workflow not registered at start-up can be run | Met | **Met** (Q2) |
| 3. Request ports, resumption from a checkpoint, and events as `TCK-WORKFLOWHOST` demands | Not met | **Met** (Q2b, Q3, Q4, Q5); the kit itself is run in WP-6.18 |
| 4. Restorable from a feed without a credential | Met (nuget.org) | **Met for the probe from a local folder feed; met in the sense of the condition only once 1.1.0 is on nuget.org** |

Condition 4 is the one with a caveat: 1.1.0 is restorable today only from the local folder, which no other machine and no CI runner has. The provider can be built and tested against it, but it cannot be merged until the owner publishes 1.1.0.

### 6.3 The local feed, and what changes on publication

`nuget.config` has a second source, `flowline-local` (`C:\Work\flowline-feed`), and maps `OssBrewers.Prism.Workflows` and `OssBrewers.Prism.Workflows.Testing` to it alone. Once 1.1.0 is on nuget.org: remove that source and its mapping, delete the two `1.1.0` folders from the local NuGet package cache (they hold the local build, whose hash differs from the published one), and restore with `./build.ps1 restore -Update`. The licences do not change: 1.1.0 has the same three dependencies as 1.0.0 (section 2, question 9), all MIT.
