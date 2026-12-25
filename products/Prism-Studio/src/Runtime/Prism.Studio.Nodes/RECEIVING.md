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
