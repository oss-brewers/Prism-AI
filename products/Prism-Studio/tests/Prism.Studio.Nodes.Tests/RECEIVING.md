# Receiving: Prism.Studio.Nodes.Tests

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the tests of what Prism.Studio.Nodes receives |
| Moved by | Prism-RAG's work package C3.2 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T7.1 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.2, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Plugins.Nodes.Tests`: the node pack's tests, with their cassettes and golden graphs, namespaces as they were. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Nothing here is compiled (`Received/**`).

## Received (Prism-RAG C3.3, 2026-12-27)

`Received/PrismRag.Api.Tests/NodeReferenceDocTests.cs`: the API host's test of the node reference documentation, which the node pack serves. Moved by `git mv` from `products/Prism-RAG/Prism-RAG`, source files only; namespaces as they were; nothing here is compiled (`Received/**`).

## Adapted (Studio T7.1, 2026-12-27)

The project is live. Moved and adapted: the tests of the nodes in final form (`Types/`: NodeTests, DataNodeTests without the document generator, ContainerNodeTests and the container golden graphs, NodeEdgeTests, IterationExecutorTests over a recording coordinator) and the moved canvas tests of the executor base (`Execution/`: ErrorPolicyTests, StepLimitTests, VariableTests, CompilerRoutingTests, with their stubs and harness, from `Prism.Studio.Canvas.Tests/Received/Canvas`). Left out: the tests of the validator, of pipelines, of Prism-RAG's run service and checkpoint store, and of database failures, which Studio has elsewhere or not at all. Still waiting here: the tests of the nodes later packages complete (agent, categorize, retrieval, memory, tool, documents, multi-agent, approval wrappers), the conformance fixtures of the old descriptors, and the API's flow integration tests.

## Adapted (Studio T10.6, 2026-12-29)

The moved tests of the retrieval and memory nodes are re-enabled against the context plane's fake of `Prism.Studio.Testing`, in `Prism.Studio.Nodes.Context.Tests` (`RetrievalNodeTests`, `MemoryNodeTests`), beside the answer node's; their cases of the moved services' settings, of retrieval over memories and of the agent node's and message node's memory are not kept. Deleted from `Received/`: `RetrievalNodeTests.cs` and `MemoryNodeTests.cs`.
