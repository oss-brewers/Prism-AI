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
