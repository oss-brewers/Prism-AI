# Phase 7 — Orchestration

**Goal.** Several agents in one piece of work: an agent delegates a task to another and reads its result, or hands the conversation over to another. Every run of the tree draws on one budget, is bounded in depth and in number, and every event says which agent produced it.

**Milestone.** M7 — Agents together.

**Effort.** 5.5 engineer-weeks in 5 work packages.

**Entry criteria.** Work packages 1.7, 1.12 and 2.3 are complete. Work package 7.5 is after version 1.0 and has no bearing on the milestone.

**Exit criteria.**

1. A tree of runs never exceeds its root's budget for tokens, cost and active time, however the work is divided, and this holds after a resume.
2. A tree deeper than `MaxDepth`, or with more agents than `MaxAgents`, is refused at the call that would exceed it, with a result that the calling model reads.
3. Delegation and handoff both survive a crash at every write (the scenarios are added to `CrashAtEveryWriteTests`).
4. Every event of a tree names its agent, its run and its parent.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 7.1 | The tree: lineage, one budget, depth | M | 1.7 |
| 7.2 | Delegation | L | 7.1, 2.3 |
| 7.3 | Handoff | M | 7.1, 2.3 |
| 7.4 | Workflows of agents | S | 1.12 |
| 7.5 | Agents in other processes | M | 1.12 |

---

### WP-7.1 — The tree: lineage, one budget, depth

**Requirements:** ORC-4, ORC-5, ORC-6; design 04 §10.1 · **Depends on:** WP-1.7 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Orchestration`)

| Type | Responsibility |
|---|---|
| `RunLineage` | A run's `root_run_id`, `parent_run_id` and `parent_call_id`, its depth, and the tenant and user it inherits. A child can never have another tenant or user than its root |
| `TreeBudget` | One budget for the tree (ORC-4): a child reserves from the root's remaining tokens, cost and active time when it starts, spends against the reservation, and returns what is left when it ends. Reservation is a conditional write on the root's run record, so that concurrent children cannot overspend. Computed from the journal after a resume |
| `TreeLimits` | `MaxDepth` and `MaxAgents` of the root's limits. The call that would exceed one is denied, as a tool result |
| Event attribution | Every event of a child carries its agent, its run, its parent run and call. A caller that streams the root can ask for the tree's events, in order per run (ORC-6) |
| Cancellation and end | Cancelling a root cancels its descendants. A root does not end while a child runs |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `TreeBudgetTests` | Component | children draw on the root's budget · two concurrent children cannot overspend · an unused reservation returns · a child that exhausts its share ends with the budget reason and the parent reads it · the budget after a resume equals the budget before |
| `TreeDepthTests` | Component | a call beyond `MaxDepth` is denied with the reason · beyond `MaxAgents` likewise · an agent that delegates to itself is bounded by depth |
| `EventAttributionTests` | Component | each event of a three-level tree names agent, run and parent · the root's stream can include the tree · a child's events are never attributed to the parent (adds to WP-1.9) |
| `TreeCancellationTests` | Component | cancelling the root ends every descendant with `Cancelled` · a child's failure does not end the root unless the definition says so |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`

**Done when:** exit criteria 1, 2 and 4 hold; no path lets a child obtain budget that the root does not have.

---

### WP-7.2 — Delegation

**Requirements:** ORC-2; design 04 §10.2 · **Depends on:** WP-7.1, WP-2.3 · **Size:** L

**Code** — `src/Prism.Agents` (`Prism.Agents.Orchestration`)

| Type | Responsibility |
|---|---|
| `AsDelegate` / the delegation tool | An agent registered as a tool of another: a descriptor with the task's schema, a risk, and a result policy. A call starts a child run of that agent through the tool pipeline, so that screening, approval and limits apply to delegation as to any call |
| `DelegationExecutor` | Starts the child with the lineage and the reservation of WP-7.1, under the host of the parent. The parent's step waits for the child as it waits for any tool: on the durable host the parent parks and holds nothing |
| Result mapping | The child's output, or its structured output, becomes the tool's result, bounded by the result policy. A child that failed or was refused yields a failed result with its end reason |
| Context rule | A child receives the task and what the definition says to pass. It does not receive the parent's history unless asked for. Its session is its own |
| Replay | The child's run identifier is derived from the parent's call identifier, so that a replayed parent step finds the child it already started and never starts a second |
| Approvals in a child | A child's approval appears in the queue with its lineage, and parks the child and the waiting parent |
| `DelegateTo`, `DelegateBinding` | *Revised 2026-12-24 (WP-7.2; STATUS.md, section 4):* the delegation tool is added by `AgentBuilder.DelegateTo`, as design 04 §10.2 names it, from a `DelegateBinding` (agent, description, risk, the conversation passed or not, whether a failure ends the run, the result limit); a risk not set is derived by the catalogue from the delegate's tools. A child's request carries its run (`PendingRequest.Run`); a child that cannot be advanced fails the calling step and records no result for the call |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.DurabilityTests`

| Test class | Tier | Cases |
|---|---|---|
| `DelegationTests` | Component, Integration | the parent receives the child's result · two delegations in one response run side by side when safe · a failed child is a failed result with the reason · the child sees the task and not the parent's history · a replayed parent step does not start a second child · an approval inside the child parks both and resumes both |
| `CrashAtEveryWriteTests` | Durability | the delegation scenario: a crash at every write of parent and child (adds to WP-4.13) |
| `CrashAtEveryWriteTests` | Component | *Revised 2026-12-24 (WP-7.2; STATUS.md, section 4):* until WP-4.13 builds the durability tier, the delegation scenario runs in `tests/Prism.Agents.Tests`, on the in-memory stores and the stepper both hosts share, with a stop before and after every write of the journal and the run store |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`, `test-durability`

**Done when:** an agent can use another agent as a tool, on both hosts, with one budget and no duplicate child after any crash.

---

### WP-7.3 — Handoff

**Requirements:** ORC-1; design 04 §10.3 · **Depends on:** WP-7.1, WP-2.3 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Orchestration`)

| Type | Responsibility |
|---|---|
| The handoff tool | A handoff is a tool call that changes the session's active agent (ADR-015). A definition lists the agents it may hand off to; each becomes a tool with a description that the model reads |
| `HandoffExecutor` | Through the pipeline: records the handoff in the journal, sets `active_agent` on the session in the step's commit, and ends the step. The next step runs under the new agent's definition, version, tools and instructions, in the same run and the same session |
| History rule | The new agent sees the conversation. What it sees of the previous agent's tool calls follows the definition's handoff filter |
| Limits | A handoff counts against `MaxAgents`. A ping-pong between two agents is caught by the loop detector |
| Framework builder | `AgentWorkflowBuilder.CreateHandoffBuilderWith` accepts `PrismAgent` instances for hosts that prefer the framework's orchestration. Design 04 §10.3 states what is governed in that case |
| `HandOffTo`, `HandoffHistory`, `HandoffLoop` | *Revised 2026-12-24 (WP-7.3; STATUS.md, section 4):* the handoff tools are added by `AgentBuilder.HandOffTo`; the filter is the target's `HandoffHistory`; the commit reads the handoff from the journal; `MaxAgents` counts the agents that held the run's conversation besides the tree's other runs; a ping-pong is caught by `HandoffLoop` beside the loop detector; after a handoff the target runs at its current version. The framework's handoff builder takes `PrismAgent` instances, whose turns are governed runs, but never hands off through them (design 04 §10.3, revised) |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.DurabilityTests`

| Test class | Tier | Cases |
|---|---|---|
| `HandoffTests` | Component | after a handoff the next step uses the new agent's instructions, model and tools · the session's active agent persists to the next run · a handoff to an agent that is not listed is denied · the handoff filter shapes the history · a ping-pong ends with `LoopDetected` · events name the agent before and after |
| `CrashAtEveryWriteTests` | Durability | the handoff scenario (adds to WP-4.13) |
| `CrashAtEveryWriteTests` | Component | *Revised 2026-12-24 (WP-7.3; STATUS.md, section 4):* the handoff scenario runs in `tests/Prism.Agents.Tests` until WP-4.13, as WP-7.2's does |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-durability`

**Done when:** a conversation can move between agents within one run and across runs of a session, and survives a crash at the moment of the handoff.

---

### WP-7.4 — Workflows of agents

**Requirements:** ORC-3; design 04 §10.4 · **Depends on:** WP-1.12 · **Size:** S

**Code** — `src/Prism.Agents` (`Prism.Agents.Framework`), `samples/MultiAgent`

| Type | Responsibility |
|---|---|
| Framework orchestrations | `PrismAgent` instances in the framework's builders: `AgentWorkflowBuilder.BuildSequential`, `BuildConcurrent`, and graphs with `AddFanOutEdge` and `AddFanInBarrierEdge`. Prism-Agents adds no orchestration engine: it supplies governed agents |
| Lineage across a workflow | When a workflow runs several governed agents, each run records the workflow's identifier as its parent reference, and a shared `TreeBudget` can be attached to the workflow |
| `AddWorkflowAgent` | Exposes such a workflow as an agent, where the framework supports it |
| `AgentWorkflowTree` | *Revised 2026-12-24 (WP-7.4; STATUS.md, section 4):* the framework does not support `Workflow.AsAIAgent()` at 1.29, so the shared tree and budget are given to a workflow by `AgentWorkflowTree.BeginAsync` and `Enter()`, and `AddWorkflowAgent` waits for the framework |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `AgentWorkflowTests` | Component | a sequential and a concurrent workflow of governed agents complete · each agent's run is journalled and limited on its own · a shared budget bounds the workflow · a failure of one agent surfaces as the framework reports it |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-samples`

**Done when:** the framework's orchestrations work with governed agents with no adapter code, and the sample shows a sequential and a concurrent case.

---

### WP-7.5 — Agents in other processes

**Requirements:** ORC-7; design 04 §10.5 · **Depends on:** WP-1.12 · **Size:** M

This work package is a Could and is after version 1.0. It ships as a preview package and is outside the release criteria.

**Code** — `src/Prism.Agents.Protocols.A2A` (package `PrismAI.Agents.Protocols.A2A`, preview)

| Type | Responsibility |
|---|---|
| Serving | `MapA2AJsonRpc` and `MapA2AHttpJson` expose a governed agent over the agent-to-agent protocol, behind the host's authentication and the tenant resolver |
| Calling | A remote agent as a tool: its card is read, its description is treated as untrusted, the call goes through the pipeline and the outbound guard, and its answer is a tool result |
| Lineage and budget | A remote agent is outside the tree's budget. The call has a limit on cost that is declared, and its time counts against the caller |

**Tests** — `tests/Prism.Agents.Protocols.A2A.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `AgentToAgentTests` | Component | a governed agent served and called over the protocol in process · an unauthenticated call is refused · a remote description cannot alter instructions · a remote failure is a failed tool result |

**Coverage:** adapter thresholds · **Verify:** `test-component -Project Prism.Agents.Protocols.A2A.Tests`

**Done when:** the preview package builds from its own solution filter and is excluded from the version 1.0 packages and from `PreviewDependencyRuleTests`' scope by name.
