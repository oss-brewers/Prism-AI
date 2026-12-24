# Phase T7 — Flows at Run Time

**Goal:** a published flow plan becomes a durable instance of Prism AI Workflow: it survives a restart at any node, waits for a person without holding a process, and runs agents as governed runs of Prism-Agents. The node pack is Prism-RAG's, moved. The source, the wiring to the host, composite nodes and the effect ledger are new. Written against [L05](../low-level-design/L05-runtime-pack.md), sections 4 to 6 and 9, and [L07](../low-level-design/L07-apps.md), section 4.2.

**Work packages:** 7 · **Engineer-weeks:** 9 · **Needs:** `RAG-C3.2` for T7.1; `RAG-C3.3` for the moved tool plugins in T7.5

| WP | Title | Size | Depends on |
|---|---|---|---|
| T7.1 | The node pack arrives | L | T5.3, T2.7; `RAG-C3.2` |
| T7.2 | The flow plan's builder and the workflow source | L | T7.1, T6.2 |
| T7.3 | Composite nodes: agent, subflow, delay | M | T7.2, T2.2 |
| T7.4 | The approval gate and questions to a person | M | T7.2 |
| T7.5 | Nodes with effects: model, tool, HTTP, code, documents | M | T7.2, T2.3 |
| T7.6 | Flows as apps: the runner and the projection from Prism AI Workflow | M | T7.3, T7.4, T3.4 |
| T7.7 | Teams at run time | M | T7.6, T6.3 |

**Exit:** a flow with a switch, a loop, an agent, an approval and an HTTP call is drawn, published, started from an API app, stopped and started twice while it runs and once while it waits, and completes with each effect done once.

---

### T7.1 — The node pack arrives

**Requirements:** STU-ORG-1, STU-ORG-3, STU-FLW-1, STU-FLW-5, STU-FLW-6, STU-EXT-1 · **Design:** L05, sections 5, 6 and 9; L01, section 3 · **Depends on:** T5.3, T2.7; `RAG-C3.2` · **Size:** L

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.2 into `src/Runtime/Prism.Studio.Nodes`: `PrismRag.Plugins.Nodes` with `PrismRag.Plugins.Nodes.Tests`; and from `Prism.Studio.Canvas` (set aside in T5.1) `NodeExecutor`, `NodeExecution`, `NodeActivation`, `VariableStore`, `ErrorPolicyExecutor`, `MissingVariablePolicy`, `IContainerNodeCompiler` and the container compilers for `loop`, `iteration` and `parallel` |
| Code | Received by document 00, section 6. Each moved node type re-registered through `StudioRuntimeBuilder.AddNodes()`, with its descriptor completed to L01, section 3 (`Kinds = flow`, `Role`, `TypeVersion = 1`, `Requires`, output values, `UiHints`); the descriptor-only copy of T5.3 is deleted, and `GET /catalog/nodes?kind=flow` is served from the pack. The executor base as L05, section 5: the limits of step 1 from the plan (`maxSteps`, `run.deadline`, tokens and cost against the `usage` scope) with the reasons `run.step_limit`, `run.time_limit`, `run.token_limit`, `run.cost_limit`; the resolved configuration with `RuleEvaluator` of T5.4 in place of text conditions; `onError` read from `config`; the three actions `fail`, `default`, `branch`; retries with doubling up to five minutes; summaries cut to 2,000 characters and left out where content is not captured. The events `NodeStartedEvent`, `NodeCompletedEvent`, `NodeFailedEvent`, `NodeAttachmentEvent`. The state scopes of section 4.2; a value over 64 KB as a blob handle; `env` never in state. The nodes without an outside effect in their final form: `begin`, `message`, `switch`, `text`, `variable-assigner`, `variable-aggregator`, `data-operations`, `list-operations`, `loop`, `iteration`, `parallel`. What the moved nodes took from Prism-RAG's own runtime (its model resolver, its run service, its sandbox, its retrieval service) is cut out behind interfaces that T7.3, T7.5 and T10.6 fill; until then those node types are registered as unavailable |
| Tests | The moved `Prism.Studio.Nodes.Tests`, green for the nodes in final form, on a bare Agent Framework workflow through `PlainAttacher`; the rest listed and re-enabled by the package that completes each · `ExecutorBaseTests`: each limit and its reason; each `onError` action; a retry on a transient failure and none on a final one; cancellation returns within 2 seconds · `VariableStoreTests`: scopes; a large value becomes a handle and reads back · `NodeTypeContractTests` of T5.3, now over real executors: every type's outputs match its descriptor · `StudioRunsNothingTests` (architecture): the pack holds no model client, no agent loop and no sandbox of its own |
| Verify | `test-unit`, `test-runtime`, `arch`, `mutation` |
| Done when | The moved nodes run under Studio's executor base, on plans in place of canvases, with nothing of Prism-RAG's runtime behind them |

### T7.2 — The flow plan's builder and the workflow source

**Requirements:** STU-FLW-2, STU-PUB-13, STU-PERF-6, STU-DEP-4 · **Design:** L05, sections 4, 4.1 and 4.2 · **Depends on:** T7.1, T6.2 · **Size:** L

| | |
|---|---|
| Starts from | The back half of the legacy `CanvasCompiler` (from a valid graph to a wired workflow); Prism-RAG's `SourceBackedWorkflowRegistry` and `SourcedWorkflowDefinition` as the shape, which stay in Prism-RAG's archive and are not moved. `Prism.Workflows.Abstractions.IWorkflowDefinitionSource`, `WorkflowLookup`, `ResolvedWorkflow`, `IWorkflowDefinition.BuildAsync(WorkflowBuildContext)`, `INotifyingWorkflow` |
| Code | In `Prism.Studio.Runtime`: `StudioWorkflowSource : IWorkflowDefinitionSource`, null for a lookup without a version, for a tenant that is not a workspace, and for an unknown artefact. `StudioFlowDefinition : IWorkflowDefinition<JsonElement, JsonElement>, INotifyingWorkflow`, with `Classify` (a `node.transient` failure asks for a retry of the instance; everything else is a dead stop). `FlowPlanBuilders` by schema and `FlowPlanBuilderV1`. `RunActivation.FromInstanceAsync(context)`: the run's identifier is the instance's idempotency key. `FlowWiring.Wire(plan)`: each node's factory asked for an `ExecutorBinding`, the edges wired with `WorkflowBuilder`, containers handed to their compilers. `IExecutorAttacher` with `HostAttacher` (`context.Node` for a step that does work, `context.UngatedNode` for plumbing, `context.Gate` for `approval`) and `PlainAttacher` for tests. `BuiltDefinitionCache` extended to workflows: one read of an artefact for each version in a process. Registered by `AddPrismStudioRuntime` beside the agent source. The legacy compiler is deleted from `Prism.Studio.Canvas` |
| Tests | `StudioWorkflowSourceTests`: each null case; a store failure is an exception · `FlowWiringTests`: each golden flow plan of T6.2 wires; the attachment kind of every node type, as a table · runtime, on Prism AI Workflow with its in-memory stores: a plan of plumbing nodes runs to its result; a tenant's gate policy cannot be put on an ungated node · component, on its PostgreSQL stores: `FlowDurabilityTests`: the host is killed after each superstep of a golden flow in turn, and the instance completes with the same result and each node completed once · `ArtefactReadCountTests`: a thousand instances of one version cause one read |
| Verify | `test-unit`, `test-runtime`, `test-component`, `arch` |
| Done when | Prism AI Workflow runs a flow that exists only as a row of `published_artefacts`, and a restart at any point loses nothing |

### T7.3 — Composite nodes: agent, subflow, delay

**Requirements:** STU-FLW-1, STU-FLW-10, STU-ORC-9, STU-ORG-3, STU-DEP-1, STU-DEP-10 · **Design:** L05, sections 4.1 and 9 · **Depends on:** T7.2, T2.2 · **Size:** M

| | |
|---|---|
| Starts from | The moved `agent` node, which ran Prism-RAG's own agent loop; `PrismAI.Agents.PrismWorkflow`'s `context.AgentNode<TIn, TOut>(…)` and `builder.AddAgentNode(node)`; `IInstanceLauncher`; `runtime_timers` of T2.7 |
| Code | `AgentNodeCompiler : IContainerNodeCompiler`: `in` (the input template and the session, `shared` or `own`), Prism-Agents' node for the artefact's name and version, `out` (the result and its sources to the node's outputs, the child run's usage added to the flow's, the activation of the node's port). The moved node's own loop is deleted. `SubflowNodeCompiler`: `start` launches the child through `IInstanceLauncher.StartAsync` with the key `<run>/<node>/<step>` and parks on `studio.flow.completed` correlated by the child's instance; `resume` reads the result; the runtime publishes that topic when a Studio flow ends. `DelayNodeCompiler`: Prism AI Workflow's timer service where one is registered; otherwise a row of `runtime_timers` and the topic `studio.timer.fired`, published by the leased job `runtime-timers` every second with `SKIP LOCKED`, marked as the interim measure of STU-DEP-1. `wait-event`. `maxDepth`: `run.depth + 1` when a child starts, `run.depth_limit` beyond it. The compiler's warning when an agent's token limit exceeds what its flow has left by design |
| Tests | `AgentNodeTests` (runtime): a flow's agent node is a child run of Prism-Agents with the flow's run as its parent, under the plan's version; its usage reaches the flow's; an agent's tool approval parks the instance and its decision resumes it; `own` and `shared` sessions · `SubflowTests`: a child started twice by a replayed superstep is one instance; the parent resumes with the child's result; a failed child follows the node's `onError` · `DelayTests`: a delay of two seconds fires once across a restart; with a timer service registered, no row is written · `DepthLimitTests` |
| Verify | `test-unit`, `test-runtime`, `test-component` |
| Done when | A flow runs agents, other flows and waits, each as the component that owns it would, and none of them twice |

### T7.4 — The approval gate and questions to a person

**Requirements:** STU-FLW-3, STU-FLW-2, STU-RUN-4 · **Design:** L05, sections 5 and 6; L07, section 4.2 · **Depends on:** T7.2 · **Size:** M

| | |
|---|---|
| Starts from | The moved `approval` and `await-response` nodes, which parked on Prism-RAG's pending requests; Prism AI Workflow's `WorkflowBuildContext.Gate<T>`, `IApprovalService`, its gate options (assignees, required approvers, expiry) |
| Code | `approval` as a gate of Prism AI Workflow: `assignTo` (people, groups, roles of the workspace, mapped to the principals Prism AI Workflow knows), `requireApprovers`, `expiresAfter`, `onExpiry` and `onRejection`, `allowModification`; the ports `approved`, `rejected`, `expired`; the outputs `decision`, `decidedBy`, `comment`, `modified`. `await-response`: the request stored under `ask/<node>`, the request port `input:<node>` raised, the instance parked, `ResumeAsync` on the answer with the fields validated against the node's `fields`. The run plane's `ListPendingAsync`, `DecideAsync` and `AnswerAsync` over `IApprovalService` and the instance's pending requests. The inbox of T3.5 extended to the prefix `wf:`: an approval step's title, details, assignees, policy text, expiry and what happens on it; `studio.inbox.not_assigned` for a person who is not an assignee |
| Tests | `ApprovalNodeTests` (runtime): one approver; two of three; a rejection takes the `rejected` port or ends the run, as set; expiry by each `onExpiry`; a modification reaches `modified` only where allowed · `AwaitResponseTests`: the instance holds no process while it waits (the host is stopped for the whole wait); an answer that does not fit the fields is refused and the wait continues · `InboxTests` (workflow): an approval step appears for its assignees only, is decided once, and a second decision is `studio.inbox.already_decided` |
| Verify | `test-unit`, `test-runtime`, `test-component` |
| Done when | A flow waits for a person for as long as it takes, and what it waits for is in the inbox of exactly the people who may answer |

### T7.5 — Nodes with effects: model, tool, HTTP, code, documents

**Requirements:** STU-FLW-1, STU-FLW-7, STU-ORG-3, STU-SEC-3 · **Design:** L05, sections 5, 6 and 7 · **Depends on:** T7.2, T2.3 · **Size:** M

| | |
|---|---|
| Starts from | The moved `model` (LLM), `categorize`, `tool`, `http-request`, `code` and `document-generator` nodes; the tool sources of T2.3; the ledger of T2.7; with `RAG-C3.3`, the moved tool plugins (`web_search`, `web_page`, `send_email`, `scholar_search`, `execute_sql`) |
| Code | `model` and `categorize`: one call through `Prism.Gateway.IModelGateway` with the run's tenant, the feature `studio.flow.model` and the tags of the run and the node; a route stays a route; structured output from the node's fields. `tool`: the inline tool plan through `ToolSourceRegistry`; where the tenant's policy says the tool's risk needs approval, the node is attached as a gate with that policy's assignees. `http-request`: the guarded client, the allowed hosts of the workspace's policy read through the artefact reader, the credential resolved by name at the call, an `Idempotency-Key` for a method that is not safe. `code`: one execution through Prism-Agents' `ISandboxProvider` with the inline sandbox plan; without a sandbox capability the type is disabled in the catalogue and refused by `CNV-302`. `document-generator`: a blob and a `NodeAttachmentEvent`. Every one of them calls `IRunEffectLedger.BeginAsync` first, with `IdempotencyKeys.For(run, node, step, call)`; a key already begun asks the target for the earlier result where it can, and otherwise fails with `node.effect_uncertain`, which is not retried. Each moved tool plugin re-seated as an `IToolSource` under `src/Plugins/Tools.*` |
| Tests | The moved tests of these nodes, re-enabled · `EffectOnceTests` (component): for each node with an effect, the host is killed between the effect and the checkpoint; after the restart the target saw one request, or the node failed with `node.effect_uncertain` and nothing was repeated · `ModelNodeTests`: the gateway's ledger records the call under the run's tag and the node's · `ToolNodeGateTests`: a destructive tool in a flow waits for approval under the tenant's policy · `HttpNodeTests`: a host outside the allowed list is refused at validation and again at run time · `CodeNodeTests`: runs in the fake sandbox with the plan's limits; no sandbox, no node · `SecretLeakTests`, extended to node summaries and checkpoints: a marker secret is in neither |
| Verify | `test-unit`, `test-runtime`, `test-component`, `test-security` |
| Done when | Every node that changes something outside the run does so once, through the component that owns the capability |

### T7.6 — Flows as apps: the runner and the projection from Prism AI Workflow

**Requirements:** STU-FLW-4, STU-API-4, STU-RUN-3, STU-TST-2, STU-OBS-1 · **Design:** L07, sections 1, 4.2 and 5; L06, section 3 · **Depends on:** T7.3, T7.4, T3.4 · **Size:** M

| | |
|---|---|
| Starts from | New, beside the agent path of T3.2 and T3.3. Prism AI Workflow's `IInstanceLauncher`, `IInstanceControl`, its instance events with the `custom.*` kinds, `TenantScope` |
| Code | `AppRunner.StartAsync` for an entry of kind `workflow`: `IRunPlane.StartAsync` with the run's identifier as the idempotency key, the start context from the request (text, fields, files, the session's variables), and the metadata `prism.studio.*`. `WorkflowEventProjector : IEventProjector`: the mapping of L07, section 4.2: instance events to `run.*`; `custom.NodeStarted`, `NodeCompleted`, `NodeFailed` and `NodeAttachment` to `node.*` and `attachment`; an agent node's child run joined in through the agent projector, with `nodeId` set, so that deltas, tool calls and guardrail verdicts of an agent inside a flow reach the same stream; gates and request ports to `approval.*` and `input.*`; the same identifiers `<sequence>.<index>` and the same rules of resumption. The run follower for workflows: `conv` variables written back to the session when the run ends or parks for input. `cancel`, `suspend` and `resume` through `IInstanceControl`. One trace from the app's request through the instance and its agents, across a wait, by the links Prism AI Workflow keeps |
| Tests | `WorkflowProjectorTests`: tables of instance events and the Studio events they give: a straight flow, a branch, a loop, an agent node with a tool call, an approval, a question, a handled failure, a failure, a cancellation · `ProjectorResumeTests`, extended: every cut point of each table · `FlowAppTests` (end to end): the phase's exit flow, with two restarts while it runs and one while it waits · `TraceShapeTests`: one trace identifier from the request to the last node, with the wait as a link, not a span of hours · `ConversationVariableTests`: a variable set in one turn is read in the next |
| Verify | `test-unit`, `test-runtime`, `test-e2e` |
| Done when | A client cannot tell from the stream which component runs its app, and the phase's exit flow passes |

### T7.7 — Teams at run time

**Requirements:** STU-ORC-4, STU-ORC-5, STU-ORC-6, STU-ORC-8, STU-ORC-9, STU-ORC-10, STU-DEP-9 · **Design:** L04, section 4; L05, section 9 · **Depends on:** T7.6, T6.3 · **Size:** M

| | |
|---|---|
| Starts from | The team plans of T6.3; the moved `multi-agent` node, whose executor is deleted: a team is plans, never a node of its own |
| Code | Nothing new in the runtime for the patterns themselves: they are flow plans of nodes that exist. What is added: the `first` rule of a concurrent team (`join: any` on `parallel`, with the other branches cancelled); the `vote` operation of `list-operations`; the group pattern's manager by rule (`round-robin`) and by agent with the structured output `{ speaker, done }`, under `maxTurns`; a team's limits for the whole tree (agents, depth, tokens, cost, time) carried as the flow's limits and, for agent-pattern teams, as Prism-Agents' tree limits. The projection's `agent.delegated`, `agent.returned` and `agent.handoff` with each member's usage, so that a run of a team shows who did what, in order, at what cost. The group pattern is marked with STU-DEP-9: it runs as a Studio flow until Prism-Agents has it as a tested orchestration. The moved `multi-agent` type is removed from the catalogue; `CanvasUpgrade` of T5.2 already turns it into a team |
| Tests | Runtime, with scripted steps, one for each pattern: `SupervisorTeamTests` and `HandoffTeamTests` (from T6.3, now through an app); `SequentialTeamTests`: each member receives the one before's output; `ConcurrentTeamTests`: members run at the same time, and each way to combine gives its result; `GroupTeamTests`: the manager chooses speakers, the conversation ends on `done` and at `maxTurns` · `TeamLimitTests`: a tree that reaches its token limit ends with the reason, whichever member spent the last token · `TeamInFlowTests`: a team as a step of a flow, and a team as a member of a team · `TeamTraceTests`: the events name each member in order with its cost |
| Verify | `test-unit`, `test-runtime`, `test-e2e` |
| Done when | Each pattern a builder can draw runs, under limits that hold for the whole tree |
