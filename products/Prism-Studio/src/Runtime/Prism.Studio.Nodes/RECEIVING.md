# Receiving: Prism.Studio.Nodes

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | `Plugins/Nodes/PrismRag.Plugins.Nodes` and `tests/PrismRag.Plugins.Nodes.Tests`; the executor base of `PrismRag.AI/Canvas` |
| Moved by | Prism-RAG's work package C3.2 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T7.1 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.2, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Plugins.Nodes`: the node pack's source files; `Received/Contracts`: the node and tool contracts of `PrismRag.Abstractions.Agents` (`WorkflowNodes.cs`, `NodeActivation.cs`, `Tools.cs`, `PluginBuilderAgentExtensions.cs`). Namespaces as they were. The executor base came with the canvas, into `Prism.Studio.Canvas/Received/Canvas/NodeExecutor.cs`. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Nothing here is compiled (`Received/**`).

## Adapted (Studio T7.1, 2026-12-27)

The project is live. Moved into place and adapted to Studio's types: the executor base and what it needs (`Execution/`: `NodeExecutor`, `ErrorPolicy`, `VariableStore` and the environment, the references resolver, `RunStepCounter`, the item bodies, the run input, `AgentRuns`), the back half of the moved compiler as `FlowWiring` over `NodeFactories`, and the node types in final form (`Types/`: begin, message, switch, text, variable-assigner, variable-aggregator, data-operations, list-operations, loop, iteration, parallel). A switch's cases and a loop's `until` are L03's rules (`FlowRules` over `RuleEvaluator`); the deadline and the cost budget join the step and token limits; a value over 64 KB goes to `IRunBlobStore`; an iteration's items run through `IChildRunCoordinator`. A factory names its type, and its descriptor is the built-in one of `Prism.Studio.Canvas`.

Still waiting here, for the package that completes each: `ModelNodes.cs` (agent: T7.3; model, categorize: T7.5; retrieval: T10.6), `ToolNodes.cs` (T7.5), `DocumentNodes.cs` (T7.5), `MemoryNodes.cs` (T10.6), await-response in `FlowNodes.cs` (T7.4), `NodesPlugin.cs` and the contracts of `Contracts/Tools.cs` and `PluginBuilderAgentExtensions.cs` (T7.5).

## Adapted (Studio T7.3 to T7.5, 2026-12-27)

T7.3: the moved agent node's own loop is deleted, with its received tests (the agent node is Prism-Agents' node, in the runtime pack). T7.4: await-response is the pack's; approval is the runtime pack's, as a gate of Prism AI Workflow. T7.5: model, categorize, HTTP request, code and the document generator are the pack's, their effects through what a runtime host registers; the document writers moved unchanged, with their tests; the tool node is the runtime pack's. Their received code is deleted. T7.7: the multi-agent node is deleted with its received tests; a team is plans of nodes that exist, never a node of its own. Still waiting here: the retrieval, answer and memory nodes (T10.6).

## Adapted (Studio T10.6, 2026-12-29)

The retrieval, answer and memory nodes are `Prism.Studio.Nodes.Context`'s (`Flows/ContextNodes.cs`), written over the context plane as the run's principal and loaded only where the deployment has a context layer; the moved retrieval and memory nodes' own services (`IRetrievalService`, `IMemoryService`) and settings are not kept. Deleted from `Received/`: `ModelNodes.cs` (what was left of it: the retrieval node and the calls it shared) and `MemoryNodes.cs`. The message node's `saveToMemory` is not kept: a flow writes memory with `memory-write`.
