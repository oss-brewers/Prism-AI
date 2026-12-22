# Framework probe findings

What compiling and running the probe against the pinned packages showed, compared with what the design assumed. The design was written from the framework source at tag `dotnet-1.16.0` and a public-API inventory of 1.22.0; the probe is the first check against the pinned 1.28.0.

**Pinned versions probed:** Microsoft Agent Framework 1.28.0, `Microsoft.Extensions.AI` 11.0.1, `ModelContextProtocol` 2.4.0. **Date:** 2026-11-24.

## Result

Every type and member listed in section 14 of design document 04 exists at the pinned versions with the shape the design assumed, including the four protected override points that a public inventory could not confirm. No name in the design had to change.

Three behaviours differ from what the design took for granted. Each is pinned down by a test in this project, and each has a consequence for the adapter layer in `PrismRag.AI`.

## Findings

| # | Finding | Evidence | Consequence |
|---|---|---|---|
| 1 | The compaction types (`CompactionProvider` and every `…CompactionStrategy`) are marked experimental, diagnostic `MAAI001`, although they ship in the stable `Microsoft.Agents.AI` package. | The build fails with `MAAI001` on any reference to them unless the diagnostic is suppressed. | `PrismRag.AI` uses compaction only behind an interface of its own, with the suppression in that one file and nowhere else. A framework upgrade may change these types without a major version, so the adapter and its tests are the only code allowed to know them. Risk R-02 covers this. |
| 2 | An executor may yield only the output types it has declared. An executor bound from a delegate declares its return type and nothing else: calling `YieldOutputAsync` from a delegate that returns nothing fails at run time with "Cannot output object of type String. Expecting one of []". | `WorkflowSmokeTests.Fan_out_and_fan_in_barrier__deliver_every_branch_to_the_join` | The node executor base class declares the types it yields when it configures its protocol. A node cannot yield an undeclared type, so the canvas compiler derives the declared types from the node's output ports. |
| 3 | Workflow state is private to the executor that wrote it unless a scope name is given. Another executor that reads the same key without a scope name gets the default value, with no error. | `WorkflowSmokeTests.State__queued_without_a_scope_name__is_private_to_the_executor_that_wrote_it` and its counterpart with a scope name | The variable store always reads and writes under a named scope for the run. A missing scope name would not fail; it would silently read nothing, so the store takes the scope as a required argument. |

## Smaller points, with no consequence beyond knowing them

- `ICheckpointStore<T>` lives in the namespace `Microsoft.Agents.AI.Workflows.Checkpointing`.
- `InProcessExecution.Lockstep` is an execution environment: checkpointing is attached with `.WithCheckpointing(manager)`. The static methods on `InProcessExecution` take the manager as an argument instead.
- `IWorkflowContext.SendMessageAsync` on the interface takes a target id; the overload without one is an extension method.
- `DelegatingAIAgent.InnerAgent` is protected, as the override points are.
- The contexts passed to a provider are nested types: `AIContextProvider.InvokingContext`, `ChatHistoryProvider.InvokedContext` and so on.
- A checkpoint is reported on `SuperStepCompletedEvent.CompletionInfo.Checkpoint`. A run that is resumed from a checkpoint with a pending request raises the request again, which is what the resume path of the run service needs.
- A Model Context Protocol tool listed by a client is an `AIFunction`, so it can be handed to an agent as it is.

## What the probe does not cover

- The preview packages (hosting, protocol adapters, shell tools): they are confined to optional adapter projects and are probed there when those are built.
- Model providers: the bridges in `Microsoft.Agents.AI.OpenAI` and `Microsoft.Agents.AI.Anthropic` are exercised by the model plugins of Phase 2.
- Performance and concurrency of the workflow engine: the smoke tests run in lockstep mode only.
